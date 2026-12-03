using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Pearlbook.Research.Model;

/// <summary>Everything the research build has recorded this session, and the report built from it.</summary>
internal sealed class ResearchData
{
    public const int MaxEvents = 5000;
    public const int MaxCaptures = 20;

    public Labels Labels { get; } = new();
    public PageTracker Pages { get; } = new();
    public StatusRequestTracker StatusRequests { get; } = new();
    public List<ResearchEvent> Events { get; } = new();
    public List<RowCapture> Captures { get; } = new();
    public Dictionary<ulong, string> Names { get; } = new();
    public List<string> GroupNames { get; set; } = new();
    public int DroppedEvents { get; private set; }

    public void Log(double atMs, EventKind kind, string text)
    {
        if (Events.Count >= MaxEvents)
        {
            Events.RemoveAt(0);
            DroppedEvents++;
        }

        Events.Add(new ResearchEvent(atMs, kind, text));
    }

    public void AddCapture(RowCapture capture)
    {
        if (Captures.Count >= MaxCaptures) Captures.RemoveAt(0);
        Captures.Add(capture);
    }

    public void Clear()
    {
        Events.Clear();
        Captures.Clear();
        DroppedEvents = 0;
    }

    public static string Seconds(double ms) => (ms / 1000).ToString("0.000", CultureInfo.InvariantCulture) + "s";
    public static string Millis(double ms) => Math.Round(ms).ToString(CultureInfo.InvariantCulture) + " ms";

    /// <summary>A Markdown report. Friends appear as labels (F001...) unless <paramref name="includeNames"/>.</summary>
    public string BuildReport(string header, bool includeNames, int timelineTail = 400)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Pearlbook research report");
        sb.AppendLine();
        sb.AppendLine(header);
        sb.AppendLine();

        sb.AppendLine("## Friend List openings");
        sb.AppendLine();
        if (Pages.Sessions.Count == 0) sb.AppendLine("None recorded. Open the Friend List with the research window open.");
        else
        {
            sb.AppendLine("| # | Trigger | Count at open | Final count | Pages | Page sizes | First page after | Last page after | Mean gap | Max gap | Cleared |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
            foreach (var s in Pages.Sessions)
            {
                var gaps = s.Gaps;
                sb.AppendLine(string.Join(" | ",
                    "| " + s.Number, s.Trigger, s.StartCount, s.LastCount, s.Pages.Count, s.PageSizes,
                    s.FirstPageAfterMs is { } f ? Millis(f) : "-",
                    s.LastPageAfterMs is { } l ? Millis(l) : "-",
                    gaps.Count > 0 ? Millis(gaps.Average()) : "-",
                    gaps.Count > 0 ? Millis(gaps.Max()) : "-",
                    s.ClearedAtMs.Count > 0 ? string.Join(",", s.ClearedAtMs.Select(c => Millis(c - s.StartMs))) : "no") + " |");
            }
        }

        if (Pages.Unattributed.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Pages that arrived while the Friend List was closed: {Pages.Unattributed.Count} " +
                          $"(sizes {string.Join(",", Pages.Unattributed.Select(p => p.Size))}), first at " +
                          $"{Seconds(Pages.Unattributed[0].AtMs)}.");
        }

        sb.AppendLine();
        sb.AppendLine("## Single-friend status requests");
        sb.AppendLine();
        if (StatusRequests.Records.Count == 0) sb.AppendLine("None seen.");
        foreach (var r in StatusRequests.Records)
        {
            sb.AppendLine($"- {Seconds(r.AtMs)} {r.Source} request for {Who(r.ContentId, includeNames)} " +
                          $"(Friend List {(r.FriendListOpen ? "open" : "closed")}): " +
                          (r.Changes.Count == 0
                               ? $"no field changed within {Millis(StatusRequestTracker.WindowMs)}"
                               : string.Join("; ", r.Changes.Select(c =>
                                   $"{c.Change.Field} {c.Change.Old} -> {c.Change.New} after {Millis(c.AfterMs)}"))));
        }

        sb.AppendLine();
        sb.AppendLine("## Row mapping");
        sb.AppendLine();
        if (Captures.Count == 0) sb.AppendLine("No row capture yet.");
        foreach (var c in Captures)
        {
            var m = RowMapping.Analyze(c, Labels);
            sb.AppendLine($"- {Seconds(c.AtMs)} ({c.Reason}): rows {m.RowCount}, proxy entries {m.ProxyCount}, " +
                          $"index entries {m.IndexCount}; rows matched by name {m.RowsMatchedByName}, " +
                          $"at the same proxy index {m.RowsAtSameProxyIndex}, matching index data {m.RowsMatchingIndexData}; " +
                          $"index data in proxy order: {(m.IndexDataInProxyOrder ? "yes" : "no")}; " +
                          $"sort {c.SortGroup}, filter {c.FilterGroup}, agent selected {c.AgentSelectedIndex}, " +
                          $"list selected {c.ListSelectedIndex}.");
            foreach (var mm in m.Mismatches) sb.AppendLine($"  - {mm}");
            sb.AppendLine($"  - rows: {string.Join(" ", c.Rows.Take(30).Select(r => Labels.ForName(r.Name) + (r.Level > 0 ? "/" + r.Level : "")))}{(c.Rows.Count > 30 ? " ..." : "")}");
            sb.AppendLine($"  - proxy: {string.Join(" ", c.Friends.Take(30).Select(f => Labels.For(f.ContentId)))}{(c.Friends.Count > 30 ? " ..." : "")}");
            sb.AppendLine($"  - index: {string.Join(" ", c.Indexes.Take(30).Select(i => Labels.For(i.ContentId)))}{(c.Indexes.Count > 30 ? " ..." : "")}");
            var stamps = c.Friends.Where(f => f.TimeStamp is not null).Take(10).ToList();
            if (stamps.Count > 0)
                sb.AppendLine($"  - time stamps: {string.Join(" ", stamps.Select(f => $"{Labels.For(f.ContentId)}={f.TimeStamp}({AsDate(f.TimeStamp!.Value)})"))}");
        }

        if (GroupNames.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Proxy name buffers: {string.Join(" | ", GroupNames.Select(n => n.Length == 0 ? "(empty)" : n))}");
        }

        if (includeNames && Names.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Labels");
            sb.AppendLine();
            foreach (var (id, label) in Labels.All.OrderBy(p => p.Value, StringComparer.Ordinal))
                sb.AppendLine($"- {label}: {(Names.TryGetValue(id, out var n) ? n : "?")}");
        }

        sb.AppendLine();
        sb.AppendLine($"## Timeline (last {Math.Min(timelineTail, Events.Count)} of {Events.Count + DroppedEvents} events)");
        sb.AppendLine();
        sb.AppendLine("```");
        foreach (var e in Events.Skip(Math.Max(0, Events.Count - timelineTail)))
            sb.AppendLine($"{Seconds(e.AtMs),10} {e.Kind,-13} {e.Text}");
        sb.AppendLine("```");
        return sb.ToString();
    }

    private string Who(ulong contentId, bool includeNames) =>
        includeNames && Names.TryGetValue(contentId, out var n) ? $"{Labels.For(contentId)} ({n})" : Labels.For(contentId);

    /// <summary>A time stamp read as Unix seconds, when it looks like one (2010 or later).</summary>
    public static string AsDate(int value) =>
        value > 1262304000
            ? DateTimeOffset.FromUnixTimeSeconds(value).UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC"
            : "not a date";
}
