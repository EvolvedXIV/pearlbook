// Game-free data captured by the research recorder. Only the BCL here: these files are also compiled into the tests.
using System;
using System.Collections.Generic;

namespace Pearlbook.Research.Model;

/// <summary>One entry of the game's friend list proxy (InfoProxyFriendList.CharData), in proxy order.</summary>
internal sealed record FriendSnapshot(
    int Index,
    ulong ContentId,
    string Name,
    ushort HomeWorld,
    ushort CurrentWorld,
    ushort Location,
    byte Job,
    ulong State,
    int Group,
    int? TimeStamp);

/// <summary>One row of the game's friend list arrays (what the window draws), in display order.</summary>
internal sealed record RowSnapshot(
    int Row,
    string Name,
    int Level,
    int JobIconId,
    int StatusIconId,
    string Activity,
    string Status);

/// <summary>One entry of the proxy's index data (InfoProxyCommonList.IndexData).</summary>
internal sealed record IndexSnapshot(int Index, ulong ContentId, ushort HomeWorld);

internal enum EventKind
{
    Agent,
    Addon,
    Proxy,
    Page,
    Friend,
    StatusRequest,
    ContextMenu,
    Zone,
    Note,
}

/// <summary>A timeline entry. Text never holds a friend's name, only their label (see <see cref="Labels"/>).</summary>
internal sealed record ResearchEvent(double AtMs, EventKind Kind, string Text);

/// <summary>A change to one field of a friend that was already in the list.</summary>
internal sealed record FriendChange(ulong ContentId, string Field, string Old, string New);

/// <summary>A row capture: the window's rows next to the proxy's entries and index, taken at one moment.</summary>
internal sealed record RowCapture(
    double AtMs,
    string Reason,
    IReadOnlyList<FriendSnapshot> Friends,
    IReadOnlyList<IndexSnapshot> Indexes,
    IReadOnlyList<RowSnapshot> Rows,
    int SortGroup,
    int FilterGroup,
    int AgentSelectedIndex,
    int ListSelectedIndex,
    IReadOnlyList<string> NameBuffers);

internal static class FriendNames
{
    /// <summary>
    /// A name as the proxy stores it. The window's rows and the proxy's name buffers put the friend's group mark
    /// (★ ● ▲ ♦ ♥ ♠ ♣) in front of the name; character names always start with a letter.
    /// </summary>
    public static string Clean(string name)
    {
        var i = 0;
        while (i < name.Length && !char.IsLetter(name[i])) i++;
        return name[i..].Trim();
    }
}

/// <summary>Stable short labels for friends (F001, F002, ...) so reports can be shared without names.</summary>
internal sealed class Labels
{
    private readonly Dictionary<ulong, string> byContentId = new();
    private readonly Dictionary<string, ulong> contentIdByName = new(StringComparer.Ordinal);

    public string For(ulong contentId)
    {
        if (contentId == 0) return "-";
        if (!byContentId.TryGetValue(contentId, out var label))
        {
            label = $"F{byContentId.Count + 1:000}";
            byContentId[contentId] = label;
        }

        return label;
    }

    public void Remember(ulong contentId, string name)
    {
        For(contentId);
        name = FriendNames.Clean(name);
        if (name.Length > 0) contentIdByName[name] = contentId;
    }

    /// <summary>The label for a name shown in the window, or "?" when no proxy entry had that name.</summary>
    public string ForName(string name) =>
        contentIdByName.TryGetValue(FriendNames.Clean(name), out var id) ? For(id) : "?";

    public IEnumerable<KeyValuePair<ulong, string>> All => byContentId;
}
