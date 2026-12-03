using System;
using System.Collections.Generic;
using System.Linq;

namespace Pearlbook.Research.Model;

/// <summary>The proxy's entry count went up: one page (or several at once) arrived.</summary>
internal sealed record PageArrival(double AtMs, int FromCount, int ToCount)
{
    public int Size => ToCount - FromCount;
}

/// <summary>One opening of the Friend List, from the open signal to the close.</summary>
internal sealed class LoadSession
{
    public required int Number { get; init; }
    public required double StartMs { get; init; }
    public required string Trigger { get; init; }
    public required int StartCount { get; init; }
    public List<PageArrival> Pages { get; } = new();
    public List<double> ClearedAtMs { get; } = new();
    public double? EndMs { get; set; }
    public int LastCount { get; set; }

    public double? FirstPageAfterMs => Pages.Count == 0 ? null : Pages[0].AtMs - StartMs;
    public double? LastPageAfterMs => Pages.Count == 0 ? null : Pages[^1].AtMs - StartMs;

    /// <summary>Time between consecutive page arrivals.</summary>
    public IReadOnlyList<double> Gaps =>
        Pages.Count < 2 ? Array.Empty<double>() : Pages.Zip(Pages.Skip(1), (a, b) => b.AtMs - a.AtMs).ToList();

    public string PageSizes => Pages.Count == 0 ? "-" : string.Join(",", Pages.Select(p => p.Size));
}

/// <summary>
/// Turns per-frame samples of the friend list proxy's entry count into page arrivals, grouped by Friend List opening.
/// </summary>
internal sealed class PageTracker
{
    private readonly List<LoadSession> sessions = new();
    private int lastCount = -1;

    public IReadOnlyList<LoadSession> Sessions => sessions;
    public LoadSession? Current { get; private set; }

    /// <summary>Page arrivals seen while the Friend List was closed (e.g. at login), with no session.</summary>
    public List<PageArrival> Unattributed { get; } = new();

    public LoadSession Begin(double nowMs, string trigger, int count)
    {
        End(nowMs);
        Current = new LoadSession
        {
            Number = sessions.Count + 1, StartMs = nowMs, Trigger = trigger, StartCount = count, LastCount = count,
        };
        sessions.Add(Current);
        lastCount = count;
        return Current;
    }

    public void End(double nowMs)
    {
        if (Current is null) return;
        Current.EndMs = nowMs;
        Current = null;
    }

    /// <summary>Feeds one sample. Returns the arrival when the count went up, null otherwise.</summary>
    public PageArrival? Sample(double nowMs, int count, out bool cleared)
    {
        cleared = false;
        if (lastCount < 0)
        {
            lastCount = count;
            return null;
        }

        if (count == lastCount) return null;

        PageArrival? arrival = null;
        if (count > lastCount)
        {
            arrival = new PageArrival(nowMs, lastCount, count);
            if (Current is not null) Current.Pages.Add(arrival);
            else Unattributed.Add(arrival);
        }
        else
        {
            cleared = true;
            Current?.ClearedAtMs.Add(nowMs);
        }

        lastCount = count;
        if (Current is not null) Current.LastCount = count;
        return arrival;
    }
}
