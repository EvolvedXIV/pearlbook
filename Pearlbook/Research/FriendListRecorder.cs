using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Agent;
using Dalamud.Game.Agent.AgentArgTypes;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using InteropGenerator.Runtime;
using Lumina.Text.ReadOnly;
using Pearlbook.Research.Model;
using AgentId = Dalamud.Game.Agent.AgentId;

namespace Pearlbook.Research;

/// <summary>
/// Phase 0: watches the vanilla Friend List and records what the game does, without changing anything. The only
/// thing it ever sends is a single-friend status request, and only when the player presses the button for it.
/// </summary>
internal sealed unsafe class FriendListRecorder : IDisposable
{
    public const string FriendListAddon = "FriendList";
    public const double ManualCooldownMs = 10_000;
    private const double FriendPollMs = 50;
    private const double SettleMs = 3000;

    private static readonly AgentId[] WatchedAgents = [AgentId.Social, AgentId.Friendlist, AgentId.ContactList];
    private static readonly AgentEvent[] WatchedAgentEvents = [AgentEvent.PreShow, AgentEvent.PostShow, AgentEvent.PreHide];

    private readonly Stopwatch clock = Stopwatch.StartNew();
    private Dictionary<ulong, FriendSnapshot> lastFriends = new();
    private double lastFriendPollMs = double.MinValue;
    private double? settleFromMs;
    private bool firstPoll = true;
    private byte lastNextRequestId, lastCurrentRequestId;
    private int lastSort = int.MinValue, lastFilter = int.MinValue;
    private ulong lastStatusRequestId, lastSelectedContentId;
    private int lastSelectedIndex = int.MinValue;
    private double lastStatusRequestAtMs;
    private ulong pendingManualRequest;
    private ulong manualRequestId;
    private double manualRequestAtMs = double.MinValue;
    private string? pendingCaptureReason;
    private int requestedUpdates;

    public ResearchData Data { get; } = new();

    /// <summary>The proxy's entries at the last poll, in proxy order. Read under a lock on <see cref="Data"/>.</summary>
    public IReadOnlyList<FriendSnapshot> CurrentFriends { get; private set; } = Array.Empty<FriendSnapshot>();

    public bool FriendListOpen { get; private set; }
    public double NowMs => clock.Elapsed.TotalMilliseconds;
    public double ManualCooldownLeftMs => Math.Max(0, manualRequestAtMs + ManualCooldownMs - NowMs);

    public FriendListRecorder()
    {
        foreach (var e in WatchedAgentEvents) Service.AgentLifecycle.RegisterListener(e, WatchedAgents, OnAgentEvent);
        Service.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, OnAnyAddon);
        Service.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, OnAnyAddon);
        Service.AddonLifecycle.RegisterListener(AddonEvent.PostRequestedUpdate, FriendListAddon, OnFriendListUpdated);
        Service.ContextMenu.OnMenuOpened += OnMenuOpened;
        Service.ClientState.TerritoryChanged += OnTerritoryChanged;
        Service.ClientState.Login += OnLogin;
        Service.ClientState.Logout += OnLogout;
        Service.Framework.Update += OnUpdate;
        Log(EventKind.Note, "Recorder started");
    }

    public void Dispose()
    {
        Service.Framework.Update -= OnUpdate;
        Service.ClientState.Logout -= OnLogout;
        Service.ClientState.Login -= OnLogin;
        Service.ClientState.TerritoryChanged -= OnTerritoryChanged;
        Service.ContextMenu.OnMenuOpened -= OnMenuOpened;
        Service.AddonLifecycle.UnregisterListener(AddonEvent.PostRequestedUpdate, FriendListAddon, OnFriendListUpdated);
        Service.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, OnAnyAddon);
        Service.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, OnAnyAddon);
        foreach (var e in WatchedAgentEvents) Service.AgentLifecycle.UnregisterListener(e, WatchedAgents, OnAgentEvent);
    }

    /// <summary>Asks for a row capture at the next frame.</summary>
    public void RequestCapture(string reason) => pendingCaptureReason = reason;

    /// <summary>Queues one RequestFriendInfo for this friend, sent at the next frame. One per 10 seconds at most.</summary>
    public bool TryRequestStatus(ulong contentId, out string why)
    {
        if (!Service.ClientState.IsLoggedIn) { why = "Not logged in."; return false; }
        if (ManualCooldownLeftMs > 0) { why = "Wait for the cooldown."; return false; }
        if (contentId == 0) { why = "No friend selected."; return false; }
        pendingManualRequest = contentId;
        manualRequestAtMs = NowMs;
        why = "";
        return true;
    }

    private void Log(EventKind kind, string text)
    {
        lock (Data) Data.Log(NowMs, kind, text);
    }

    private static int ProxyCount()
    {
        var proxy = InfoProxyFriendList.Instance();
        return proxy == null ? 0 : (int)proxy->EntryCount;
    }

    private void OnAgentEvent(AgentEvent type, AgentArgs args)
    {
        try
        {
            var count = ProxyCount();
            Log(EventKind.Agent, $"{args.AgentId} {type} (proxy entries {count})");
            if (args.AgentId != AgentId.Friendlist) return;
            lock (Data)
            {
                if (type == AgentEvent.PreShow) Data.Pages.Begin(NowMs, "agent show", count);
                else if (type == AgentEvent.PreHide) Data.Pages.End(NowMs);
            }
        }
        catch (Exception e)
        {
            Service.Log.Error(e, "Agent event failed");
        }
    }

    private void OnAnyAddon(AddonEvent type, AddonArgs args)
    {
        try
        {
            var name = args.AddonName;
            if (!name.Contains("Friend", StringComparison.OrdinalIgnoreCase)
                && !name.Contains("Social", StringComparison.OrdinalIgnoreCase)
                && !name.Contains("Contact", StringComparison.OrdinalIgnoreCase)) return;

            var count = ProxyCount();
            Log(EventKind.Addon, $"{name} {type} (proxy entries {count})");
            if (name != FriendListAddon) return;

            if (type == AddonEvent.PostSetup)
            {
                FriendListOpen = true;
                requestedUpdates = 0;
                lock (Data)
                    if (Data.Pages.Current is null) Data.Pages.Begin(NowMs, "addon setup", count);
            }
            else if (type == AddonEvent.PreFinalize)
            {
                FriendListOpen = false;
                CaptureRows("window closing");
                lock (Data) Data.Pages.End(NowMs);
            }
        }
        catch (Exception e)
        {
            Service.Log.Error(e, "Addon event failed");
        }
    }

    private void OnFriendListUpdated(AddonEvent type, AddonArgs args)
    {
        try
        {
            requestedUpdates++;
            var rows = ReadRows();
            string first;
            lock (Data) first = string.Join(" ", rows.Take(5).Select(r => Data.Labels.ForName(r.Name)));
            Log(EventKind.Addon, $"FriendList update #{requestedUpdates}: {rows.Count} rows, first {first}");
        }
        catch (Exception e)
        {
            Service.Log.Error(e, "FriendList update failed");
        }
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        try
        {
            if (args.AddonName is not { } addonName || !addonName.Contains("Friend", StringComparison.OrdinalIgnoreCase)) return;
            var target = args.Target as MenuTargetDefault;
            var agent = AgentFriendlist.Instance();
            var list = FriendListComponent();
            string label;
            lock (Data) label = target is null ? "-" : Data.Labels.For(target.TargetContentId);
            Log(EventKind.ContextMenu,
                $"right-click menu in {args.AddonName}: target {label}, agent selected index " +
                $"{(agent == null ? -1 : agent->SelectedIndex)}, list selected {(list == null ? -1 : list->SelectedItemIndex)}, " +
                $"list hovered {(list == null ? -1 : list->HoveredItemIndex)}");
        }
        catch (Exception e)
        {
            Service.Log.Error(e, "Context menu event failed");
        }
    }

    private void OnTerritoryChanged(uint territory) => Log(EventKind.Zone, $"zone changed to {territory} (proxy entries {ProxyCount()})");
    private void OnLogin() => Log(EventKind.Zone, $"login (proxy entries {ProxyCount()})");
    private void OnLogout(int type, int code) => Log(EventKind.Zone, $"logout (proxy entries {ProxyCount()})");

    private void OnUpdate(IFramework framework)
    {
        try
        {
            Poll();
        }
        catch (Exception e)
        {
            Service.Log.Error(e, "Recorder poll failed");
        }
    }

    private void Poll()
    {
        var proxy = InfoProxyFriendList.Instance();
        if (proxy == null) return;
        var now = NowMs;
        var count = (int)proxy->EntryCount;

        SendManualRequest(now);

        PageArrival? arrival;
        bool cleared;
        LoadSession? session;
        lock (Data)
        {
            arrival = Data.Pages.Sample(now, count, out cleared);
            session = Data.Pages.Current;
        }

        if (arrival is not null)
        {
            var since = session is null ? "Friend List closed" : $"{ResearchData.Millis(now - session.StartMs)} after open";
            Log(EventKind.Page, $"+{arrival.Size} entries ({arrival.FromCount} -> {arrival.ToCount}), {since}");
            settleFromMs = now;
        }

        if (cleared) Log(EventKind.Proxy, $"entries dropped to {count}");

        if (firstPoll || proxy->NextRequestId != lastNextRequestId || proxy->CurrentRequestId != lastCurrentRequestId)
        {
            Log(EventKind.Proxy, $"request ids: next {proxy->NextRequestId}, current {proxy->CurrentRequestId}");
            lastNextRequestId = proxy->NextRequestId;
            lastCurrentRequestId = proxy->CurrentRequestId;
        }

        var sort = (int)proxy->SortGroup;
        var filter = (int)proxy->FilterGroup;
        if (sort != lastSort || filter != lastFilter)
        {
            Log(EventKind.Proxy, $"sort {proxy->SortGroup} ({sort}), filter {proxy->FilterGroup} ({filter})");
            lastSort = sort;
            lastFilter = filter;
        }

        PollAgent(now);

        if (arrival is not null || cleared || now - lastFriendPollMs >= FriendPollMs)
        {
            lastFriendPollMs = now;
            PollFriends(now, proxy);
        }

        if (settleFromMs is { } s && now - s >= SettleMs)
        {
            settleFromMs = null;
            if (FriendListOpen) pendingCaptureReason ??= "3 s after the last page";
        }

        if (pendingCaptureReason is { } reason)
        {
            pendingCaptureReason = null;
            CaptureRows(reason);
        }

        firstPoll = false;
    }

    private void SendManualRequest(double now)
    {
        if (pendingManualRequest == 0) return;
        var id = pendingManualRequest;
        pendingManualRequest = 0;
        var agent = AgentFriendlist.Instance();
        if (agent == null)
        {
            Log(EventKind.StatusRequest, "Pearlbook request skipped: no Friend List agent");
            return;
        }

        manualRequestId = id;
        manualRequestAtMs = now;
        string label;
        lock (Data) label = Data.Labels.For(id);
        Log(EventKind.StatusRequest, $"Pearlbook sends RequestFriendInfo for {label} (Friend List {(FriendListOpen ? "open" : "closed")})");
        agent->RequestFriendInfo(id);
    }

    private void PollAgent(double now)
    {
        var agent = AgentFriendlist.Instance();
        if (agent == null) return;

        if (agent->StatusRequestContentId != lastStatusRequestId)
        {
            var id = agent->StatusRequestContentId;
            lock (Data)
            {
                if (id != 0)
                {
                    var source = id == manualRequestId && now - manualRequestAtMs < 1000 ? "Pearlbook" : "game";
                    Data.StatusRequests.OnRequest(now, id, source, FriendListOpen);
                    Data.Log(now, EventKind.StatusRequest, $"status request set for {Data.Labels.For(id)} ({source})");
                    lastStatusRequestAtMs = now;
                }
                else
                {
                    Data.Log(now, EventKind.StatusRequest,
                        $"status request cleared ({Data.Labels.For(lastStatusRequestId)}, {ResearchData.Millis(now - lastStatusRequestAtMs)} after it was set)");
                }
            }

            lastStatusRequestId = id;
        }

        if (agent->SelectedContentId != lastSelectedContentId || agent->SelectedIndex != lastSelectedIndex)
        {
            lastSelectedContentId = agent->SelectedContentId;
            lastSelectedIndex = agent->SelectedIndex;
            string label;
            lock (Data) label = Data.Labels.For(lastSelectedContentId);
            Log(EventKind.Agent, $"selected friend {label}, index {lastSelectedIndex}");
        }
    }

    private void PollFriends(double now, InfoProxyFriendList* proxy)
    {
        var friends = ReadFriends(proxy);
        var byId = new Dictionary<ulong, FriendSnapshot>(friends.Count);
        foreach (var f in friends) byId.TryAdd(f.ContentId, f);

        lock (Data)
        {
            foreach (var f in friends)
            {
                Data.Labels.Remember(f.ContentId, f.Name);
                if (f.Name.Length > 0) Data.Names[f.ContentId] = f.Name;
            }

            var changes = FriendDiff.Compare(lastFriends, byId);
            var moved = 0;
            foreach (var c in changes)
            {
                if (c.Field == "Index") { moved++; continue; }
                var request = Data.StatusRequests.OnChange(now, c);
                var note = request is null ? "" : $" ({ResearchData.Millis(now - request.AtMs)} after a {request.Source} status request)";
                Data.Log(now, EventKind.Friend, $"{Data.Labels.For(c.ContentId)} {c.Field} {c.Old} -> {c.New}{note}");
            }

            if (moved > 0) Data.Log(now, EventKind.Friend, $"{moved} entries changed position in the proxy");
            if (Data.GroupNames.Count == 0 && friends.Count > 0) Data.GroupNames = ReadNameBuffers(proxy);
            CurrentFriends = friends;
        }

        lastFriends = byId;
    }

    private static List<FriendSnapshot> ReadFriends(InfoProxyFriendList* proxy)
    {
        var list = new List<FriendSnapshot>();
        if (proxy->CharData == null) return list;
        var span = proxy->CharDataSpan;
        var stamps = proxy->TimeStamps;
        var count = Math.Min((int)proxy->EntryCount, span.Length);
        for (var i = 0; i < count; i++)
        {
            ref readonly var c = ref span[i];
            list.Add(new FriendSnapshot(i, c.ContentId, c.NameString, c.HomeWorld, c.CurrentWorld, c.Location, c.Job,
                                        (ulong)c.State, (int)c.Group, i < stamps.Length ? stamps[i] : null));
        }

        return list;
    }

    private static List<IndexSnapshot> ReadIndexes(InfoProxyFriendList* proxy)
    {
        var list = new List<IndexSnapshot>();
        if (proxy->IndexData == null) return list;
        var span = proxy->CharIndexSpan;
        var count = Math.Min(span.Length, 256);
        for (var i = 0; i < count; i++) list.Add(new IndexSnapshot(i, span[i].ContentId, span[i].HomeWorld));
        return list;
    }

    private static List<string> ReadNameBuffers(InfoProxyFriendList* proxy)
    {
        var names = new List<string>();
        var buffers = proxy->Names;
        for (var i = 0; i < buffers.Length; i++) names.Add(buffers[i].ValueString);
        return names;
    }

    private static List<RowSnapshot> ReadRows()
    {
        var rows = new List<RowSnapshot>();
        var numbers = FriendListNumberArray.Instance();
        var strings = FriendListStringArray.Instance();
        if (numbers == null || strings == null) return rows;

        var n = numbers->FriendCountInGroup > 0 ? numbers->FriendCountInGroup : numbers->TotalFriendCount;
        n = Math.Clamp(n, 0, Math.Min(numbers->Friends.Length, strings->Friends.Length));
        for (var r = 0; r < n; r++)
        {
            ref var num = ref numbers->Friends[r];
            ref var str = ref strings->Friends[r];
            rows.Add(new RowSnapshot(r, Text(str.PlayerName), num.Level, num.JobIconId, num.StatusIconId,
                                     Text(str.Activity), Text(str.Status)));
        }

        return rows;
    }

    private static string Text(CStringPointer p) => p.HasValue ? new ReadOnlySeStringSpan(p.Value).ExtractText() : "";

    private static FFXIVClientStructs.FFXIV.Component.GUI.AtkComponentList* FriendListComponent()
    {
        var addon = Service.GameGui.GetAddonByName<AddonFriendList>(FriendListAddon);
        return addon == null || !addon->IsReady ? null : addon->FriendList;
    }

    private void CaptureRows(string reason)
    {
        var proxy = InfoProxyFriendList.Instance();
        if (proxy == null) return;
        var agent = AgentFriendlist.Instance();
        var list = FriendListComponent();
        var capture = new RowCapture(NowMs, reason, ReadFriends(proxy), ReadIndexes(proxy), ReadRows(),
                                     (int)proxy->SortGroup, (int)proxy->FilterGroup,
                                     agent == null ? -1 : agent->SelectedIndex,
                                     list == null ? -1 : list->SelectedItemIndex);
        lock (Data)
        {
            foreach (var f in capture.Friends) Data.Labels.Remember(f.ContentId, f.Name);
            Data.AddCapture(capture);
            var m = RowMapping.Analyze(capture, Data.Labels);
            Data.Log(NowMs, EventKind.Note,
                $"row capture ({reason}): {m.RowCount} rows, {m.RowsAtSameProxyIndex} at the same proxy index, " +
                $"{m.RowsMatchingIndexData} matching index data");
        }
    }
}
