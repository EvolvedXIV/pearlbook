using System.Collections.Generic;
using System.Globalization;

namespace Pearlbook.Research.Model;

internal static class FriendDiff
{
    /// <summary>
    /// Field changes for friends present in both snapshots. Friends that appear or disappear are page arrivals or
    /// list clears, which the page tracker reports, so they are left out here.
    /// </summary>
    public static List<FriendChange> Compare(
        IReadOnlyDictionary<ulong, FriendSnapshot> before, IReadOnlyDictionary<ulong, FriendSnapshot> after)
    {
        var changes = new List<FriendChange>();
        foreach (var (id, now) in after)
        {
            if (!before.TryGetValue(id, out var was)) continue;
            Add(changes, id, "State", Hex(was.State), Hex(now.State), was.State != now.State);
            Add(changes, id, "CurrentWorld", Num(was.CurrentWorld), Num(now.CurrentWorld), was.CurrentWorld != now.CurrentWorld);
            Add(changes, id, "Location", Num(was.Location), Num(now.Location), was.Location != now.Location);
            Add(changes, id, "Job", Num(was.Job), Num(now.Job), was.Job != now.Job);
            Add(changes, id, "Group", Num(was.Group), Num(now.Group), was.Group != now.Group);
            Add(changes, id, "TimeStamp", Opt(was.TimeStamp), Opt(now.TimeStamp), was.TimeStamp != now.TimeStamp);
            Add(changes, id, "Index", Num(was.Index), Num(now.Index), was.Index != now.Index);
        }

        return changes;
    }

    private static void Add(List<FriendChange> list, ulong id, string field, string old, string @new, bool changed)
    {
        if (changed) list.Add(new FriendChange(id, field, old, @new));
    }

    public static string Hex(ulong v) => "0x" + v.ToString("X", CultureInfo.InvariantCulture);
    private static string Num(long v) => v.ToString(CultureInfo.InvariantCulture);
    private static string Opt(int? v) => v?.ToString(CultureInfo.InvariantCulture) ?? "-";
}

/// <summary>A single-friend status request (AgentFriendlist.StatusRequestContentId set), and what changed after it.</summary>
internal sealed class StatusRequestRecord
{
    public required double AtMs { get; init; }
    public required ulong ContentId { get; init; }
    public required string Source { get; init; }
    public bool FriendListOpen { get; init; }
    public List<(double AfterMs, FriendChange Change)> Changes { get; } = new();
}

internal sealed class StatusRequestTracker
{
    /// <summary>Changes this long after a request are attributed to it.</summary>
    public const double WindowMs = 5000;

    private readonly List<StatusRequestRecord> records = new();
    public IReadOnlyList<StatusRequestRecord> Records => records;

    public StatusRequestRecord OnRequest(double nowMs, ulong contentId, string source, bool friendListOpen)
    {
        var record = new StatusRequestRecord
        {
            AtMs = nowMs, ContentId = contentId, Source = source, FriendListOpen = friendListOpen,
        };
        records.Add(record);
        return record;
    }

    /// <summary>Attributes a change to the latest request for that friend, if it is recent enough.</summary>
    public StatusRequestRecord? OnChange(double nowMs, FriendChange change)
    {
        for (var i = records.Count - 1; i >= 0; i--)
        {
            var r = records[i];
            if (nowMs - r.AtMs > WindowMs) break;
            if (r.ContentId != change.ContentId) continue;
            r.Changes.Add((nowMs - r.AtMs, change));
            return r;
        }

        return null;
    }
}
