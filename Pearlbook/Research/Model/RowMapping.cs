using System.Collections.Generic;
using System.Linq;

namespace Pearlbook.Research.Model;

internal sealed record RowMappingResult(
    int RowCount,
    int ProxyCount,
    int IndexCount,
    int RowsMatchedByName,
    int RowsAtSameProxyIndex,
    int RowsMatchingIndexData,
    bool IndexDataInProxyOrder,
    IReadOnlyList<string> Mismatches);

/// <summary>
/// Answers "which list does the window's row order follow?": the proxy's entries (CharData), its index (IndexData),
/// or neither. Rows only carry names, so they are matched to entries by name.
/// </summary>
internal static class RowMapping
{
    public static RowMappingResult Analyze(RowCapture capture, Labels labels, int maxMismatches = 10)
    {
        var byName = new Dictionary<string, FriendSnapshot>();
        foreach (var f in capture.Friends)
            if (f.Name.Length > 0) byName.TryAdd(f.Name, f);

        int matched = 0, sameIndex = 0, matchesIndexData = 0;
        var mismatches = new List<string>();
        foreach (var row in capture.Rows)
        {
            if (!byName.TryGetValue(row.Name, out var friend))
            {
                if (mismatches.Count < maxMismatches) mismatches.Add($"row {row.Row}: name not in proxy entries");
                continue;
            }

            matched++;
            var atSameIndex = friend.Index == row.Row;
            var index = row.Row < capture.Indexes.Count ? capture.Indexes[row.Row] : null;
            var indexMatches = index is not null && index.ContentId == friend.ContentId;
            if (atSameIndex) sameIndex++;
            if (indexMatches) matchesIndexData++;
            if (!atSameIndex && !indexMatches && mismatches.Count < maxMismatches)
                mismatches.Add($"row {row.Row}: {labels.For(friend.ContentId)} is proxy entry {friend.Index}, " +
                               $"index[{row.Row}] is {(index is null ? "missing" : labels.For(index.ContentId))}");
        }

        var n = System.Math.Min(capture.Friends.Count, capture.Indexes.Count);
        var indexInProxyOrder = n > 0 && Enumerable.Range(0, n)
            .All(i => capture.Indexes[i].ContentId == capture.Friends[i].ContentId);

        return new RowMappingResult(capture.Rows.Count, capture.Friends.Count, capture.Indexes.Count, matched,
                                    sameIndex, matchesIndexData, indexInProxyOrder, mismatches);
    }
}
