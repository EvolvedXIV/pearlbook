# Phase 0 findings

What the research build recorded in game. Round 1: 0.0.1.0, 2026-12-03, a list of 100 friends, English client,
the Friend List opened and closed 5 times, every filter group and sort tried.

## Round 1 (0.0.1.0)

### How the list loads

| Measure | Value (4 timed openings) |
|---|---|
| Page size | 10 entries, every page |
| First page after the open | 155 to 188 ms |
| Time between pages | 337 to 344 ms on average, 399 ms at most |
| Last page (100 friends) | 3208 to 3284 ms |

- **Every opening starts from nothing.** The proxy still holds the full list from the last opening (100 entries at
  `AgentEvent.PreShow`), and the game clears it during the agent's Show (0 entries at `PostShow`), bumps the
  request id by one, and fetches all 10 pages again, one after another.
- **One request id per opening** (`NextRequestId`/`CurrentRequestId` went 3/4, 4/5, ...), so the pages belong to
  one request and arrive in a chain. 200 friends would take about 6.7 s.
- **The list survives a closed window.** Between openings the proxy keeps all entries, with their last known data.

### Sorting

- While pages arrive, the window shows friends in arrival order: the order they were added.
- **When the last page arrives, the game re-sorts the proxy's entries in place** (90 of 100 changed position) with
  the chosen sort (here 4, home world), and the window follows. That's the "sort applied at the end" seen in game.
- **The window's rows follow the proxy's entries exactly** (`CharData`, row *i* = entry *i*). The 27 rows that
  first looked unmatched are friends with a group mark, whose row name starts with the mark (★ ● ♦ ♠ ♣). Fixed in
  0.0.2.0's matching.
- `IndexData` is not the display order: it stays in arrival order with one swap at the front. It looks like a
  lookup index, not something the window reads.
- The filter (group) is applied to the rows only: with filter 7 the window had 1 row while the proxy kept 100.

### Data that arrives later or by itself

- **Current world fills in after the last page** for some online friends (0.4 to 0.6 s later, e.g. world 0 → 39).
- **While the window was closed**, 5 s after the last close, one friend went from offline to online (state
  `0x800000000000`, current world 0 → 80) and the list re-sorted itself (18 entries moved). Either the server pushes
  friends' logins, or this was the refresh done at the end of the test. Round 2 checks this.

### Fields

- `InfoProxyFriendList.TimeStamps`: Unix times from 2014 to 2026, rising in arrival order. **Very likely the date
  each friend was added.** They stay in arrival-order slots and are not re-sorted with the entries, so slot *i* is
  not entry *i* after the sort.
- `InfoProxyFriendList.Names`: friends' display names, with the group mark in front (one buffer per friend, the rest
  empty). Not group names. 0.0.1.0's report printed them by mistake; 0.0.2.0 only compares them by slot.
- `AgentFriendlist.StatusRequestContentId` was never set by anything in round 1, so whatever triggers a
  single-friend status request in vanilla wasn't among these actions.

### What this means for the plan

- **Instant open is a display problem, not a data problem.** At the moment the list opens, the previous list is
  still in memory; the game throws it away and waits ~3.2 s for the same data. Pearlbook can show the cached rows
  during those 3 seconds.
- **Option A becomes concrete:** the game itself re-sorts `CharData` in place after the last page and the window
  follows. Pearlbook can impose its own order the same way, after the last page, so rows and entries stay aligned.
  Whether the right-click menu acts on the row index (and so stays correct) is round 2's question.
- No sign yet of a cheap single-friend status check in vanilla; round 2 tests `RequestFriendInfo` directly.

## Round 2 (0.0.2.0): to do

1. Click and hover friends, to see whether either sets a status request.
2. Right-click an online and an offline friend, to see which index the menu acts on.
3. Press the status button for one online and one offline friend.
4. Leave the list closed for 10+ minutes, to see whether logins and logouts arrive on their own.
