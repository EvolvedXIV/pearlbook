using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Lumina.Excel.Sheets;
using Pearlbook.Research;
using Pearlbook.Research.Model;

namespace Pearlbook.Windows;

/// <summary>Shows what the recorder has seen, and builds the report to paste back into the project thread.</summary>
internal sealed class ResearchWindow : Window
{
    private readonly FriendListRecorder recorder;
    private bool hideNames = true;
    private bool followTimeline = true;
    private ulong selectedFriend;
    private string message = "";

    public ResearchWindow(FriendListRecorder recorder) : base("Pearlbook research###PearlbookResearch")
    {
        this.recorder = recorder;
        Size = new Vector2(760, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(520, 360), MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public override void Draw()
    {
        try
        {
            using var tabs = ImRaii.TabBar("##tabs");
            if (!tabs) return;
            using (var tab = ImRaii.TabItem("Overview")) if (tab) DrawOverview();
            using (var tab = ImRaii.TabItem("Friends")) if (tab) DrawFriends();
            using (var tab = ImRaii.TabItem("Timeline")) if (tab) DrawTimeline();
        }
        catch (Exception e)
        {
            Service.Log.Error(e, "Research window failed");
        }
    }

    private static void Section(string title)
    {
        ImGui.Spacing();
        ImGui.TextColored(ImGuiColors.DalamudViolet, title);
        ImGui.Separator();
    }

    private void DrawOverview()
    {
        using var child = ImRaii.Child("##overview");
        ImGui.TextWrapped("This research build changes nothing in the game. It records how the vanilla Friend List " +
                          "loads, so Pearlbook can be built on what the game really does.");

        Section("What to do (round 2)");
        ImGui.TextWrapped("1. Keep this window open. Open the Friend List and wait until it has loaded.");
        ImGui.TextWrapped("2. Click a friend once, then hover over another friend for a few seconds.");
        ImGui.TextWrapped("3. Right-click a friend, then close the menu without picking anything. Do this for an " +
                          "online friend and for an offline one.");
        ImGui.TextWrapped("4. In the Friends tab, select an online friend and press the status button. After 10 " +
                          "seconds, do the same for an offline friend.");
        ImGui.TextWrapped("5. Close the Friend List and leave the game running for 10 minutes or more, so friends " +
                          "log in and out while it's closed. Don't open it during that time.");
        ImGui.TextWrapped("6. Press \"Copy report\" and paste it into the project thread.");

        Section("Now");
        lock (recorder.Data)
        {
            ImGui.TextUnformatted($"Friend List open: {(recorder.FriendListOpen ? "yes" : "no")}    " +
                                  $"Entries in the game's list: {recorder.CurrentFriends.Count}    " +
                                  $"Events: {recorder.Data.Events.Count}");

            Section("Friend List openings");
            var sessions = recorder.Data.Pages.Sessions;
            if (sessions.Count == 0) ImGui.TextDisabled("None yet.");
            else DrawSessions(sessions);
        }

        Section("Report");
        ImGui.Checkbox("Hide friends' names in the report (shown as F001, F002, ...)", ref hideNames);
        if (ImGui.Button("Copy report"))
        {
            ImGui.SetClipboardText(BuildReport());
            message = "Report copied to the clipboard.";
        }

        ImGui.SameLine();
        if (ImGui.Button("Save report to a file")) SaveReport();
        ImGui.SameLine();
        if (ImGui.Button("Capture rows now")) recorder.RequestCapture("button");
        ImGui.SameLine();
        if (ImGui.Button("Clear timeline"))
            lock (recorder.Data) recorder.Data.Clear();
        if (message.Length > 0) ImGui.TextWrapped(message);
    }

    private static void DrawSessions(System.Collections.Generic.IReadOnlyList<LoadSession> sessions)
    {
        const ImGuiTableFlags flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit;
        using var table = ImRaii.Table("##sessions", 7, flags);
        if (!table) return;
        foreach (var h in new[] { "#", "Trigger", "Entries", "Pages", "Page sizes", "First page", "Last page" })
            ImGui.TableSetupColumn(h);
        ImGui.TableHeadersRow();
        foreach (var s in sessions)
        {
            ImGui.TableNextRow();
            Cell(s.Number.ToString(CultureInfo.InvariantCulture));
            Cell(s.Trigger);
            Cell($"{s.StartCount} -> {s.LastCount}");
            Cell(s.Pages.Count.ToString(CultureInfo.InvariantCulture));
            Cell(s.PageSizes);
            Cell(s.FirstPageAfterMs is { } f ? ResearchData.Millis(f) : "-");
            Cell(s.LastPageAfterMs is { } l ? ResearchData.Millis(l) : "-");
        }
    }

    private static void Cell(string text)
    {
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(text);
    }

    private void DrawFriends()
    {
        var cooldown = recorder.ManualCooldownLeftMs;
        using (ImRaii.Disabled(selectedFriend == 0 || cooldown > 0))
        {
            if (ImGui.Button("Ask the game for this friend's status"))
                message = recorder.TryRequestStatus(selectedFriend, out var why) ? "Request sent; see the Timeline tab." : why;
        }

        ImGui.SameLine();
        ImGui.TextDisabled(cooldown > 0 ? $"next request in {Math.Ceiling(cooldown / 1000)} s" : "one request per 10 s");
        if (message.Length > 0) ImGui.TextWrapped(message);

        const ImGuiTableFlags flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY |
                                      ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.Resizable;
        using var table = ImRaii.Table("##friends", 9, flags, new Vector2(0, -1));
        if (!table) return;
        foreach (var h in new[] { "Label", "Name", "Home", "Current", "Job", "Status", "Location", "Group", "Slot time stamp" })
            ImGui.TableSetupColumn(h);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();

        lock (recorder.Data)
        {
            foreach (var f in recorder.CurrentFriends)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var label = recorder.Data.Labels.For(f.ContentId);
                if (ImGui.Selectable($"{label}##{f.ContentId}", selectedFriend == f.ContentId,
                                     ImGuiSelectableFlags.SpanAllColumns, Vector2.Zero))
                    selectedFriend = f.ContentId;
                Cell(f.Name);
                Cell(WorldName(f.HomeWorld));
                Cell(WorldName(f.CurrentWorld));
                Cell(JobName(f.Job));
                Cell(StatusText(f.State));
                Cell(PlaceName(f.Location));
                Cell(((InfoProxyCommonList.DisplayGroup)f.Group).ToString());
                Cell(f.TimeStamp is { } t ? $"{t} ({ResearchData.AsDate(t)})" : "-");
            }
        }
    }

    private void DrawTimeline()
    {
        ImGui.Checkbox("Follow new events", ref followTimeline);
        const ImGuiTableFlags flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY |
                                      ImGuiTableFlags.SizingFixedFit;
        using var table = ImRaii.Table("##timeline", 3, flags, new Vector2(0, -1));
        if (!table) return;
        ImGui.TableSetupColumn("Time");
        ImGui.TableSetupColumn("Kind");
        ImGui.TableSetupColumn("What", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();
        lock (recorder.Data)
        {
            var events = recorder.Data.Events;
            foreach (var e in events.Skip(Math.Max(0, events.Count - 1000)))
            {
                ImGui.TableNextRow();
                Cell(ResearchData.Seconds(e.AtMs));
                Cell(e.Kind.ToString());
                Cell(e.Text);
            }
        }

        if (followTimeline && ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 40) ImGui.SetScrollHereY(1);
    }

    private string BuildReport()
    {
        var version = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "?";
        var header = $"Pearlbook {version}, {DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC, " +
                     $"client language {Service.ClientState.ClientLanguage}, recorded for {ResearchData.Seconds(recorder.NowMs)}.";
        lock (recorder.Data) return recorder.Data.BuildReport(header, !hideNames);
    }

    private void SaveReport()
    {
        try
        {
            var dir = Service.PluginInterface.GetPluginConfigDirectory();
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"report-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.md");
            File.WriteAllText(path, BuildReport());
            message = $"Saved to {path}";
        }
        catch (Exception e)
        {
            message = "Could not save the report: " + e.Message;
            Service.Log.Error(e, "Could not save the report");
        }
    }

    private static string WorldName(ushort id) =>
        id == 0 ? "-" : Service.DataManager.GetExcelSheet<World>().GetRowOrDefault(id)?.Name.ExtractText() ?? id.ToString(CultureInfo.InvariantCulture);

    private static string JobName(byte id) =>
        id == 0 ? "-" : Service.DataManager.GetExcelSheet<ClassJob>().GetRowOrDefault(id)?.Abbreviation.ExtractText() ?? id.ToString(CultureInfo.InvariantCulture);

    private static string PlaceName(ushort territory)
    {
        if (territory == 0) return "-";
        var row = Service.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory);
        var name = row?.PlaceName.ValueNullable?.Name.ExtractText();
        return string.IsNullOrEmpty(name) ? territory.ToString(CultureInfo.InvariantCulture) : name;
    }

    private static string StatusText(ulong state)
    {
        var s = (InfoProxyCommonList.CharacterData.OnlineStatus)state;
        var online = s.HasFlag(InfoProxyCommonList.CharacterData.OnlineStatus.Online) ? "Online" : "Offline";
        return $"{online} ({FriendDiff.Hex(state)})";
    }
}
