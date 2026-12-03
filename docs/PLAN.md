# Pearlbook plan

Pearlbook makes the vanilla Friend List fast and useful without replacing the window. This plan covers what the game
gives us, the approach, and the phases in priority order. It is based on the `dalamud-plugin` skill in
`EvolvedXIV/dalamud_reference` and on the API 15 assemblies (Dalamud 15.0.4, FFXIVClientStructs as shipped with it).

**Rules for the whole project**

- Plain Dalamud plugin: Dalamud services, FFXIVClientStructs and Lumina (all ship with Dalamud). No third-party UI
  libraries.
- Keep the vanilla Friend List window (`FriendList` addon). Keyboard first; full controller support in a later phase.
- Never send the server anything the normal client wouldn't, and never faster than it would.
- Anything below marked **(to verify)** is read from ClientStructs names and docs but not yet seen in game. Phase 0
  exists to check those before we build on them.

## 1. What the game gives us

### How the Friend List opens

Every entry point (Social menu, keybind, main menu, `/friendlist`) goes through the Friend List agent
(`AgentFriendlist`, `AgentId.Friendlist` = 59). Dalamud 15's `IAgentLifecycle` can listen to it:
`RegisterListener(AgentEvent.PreShow, AgentId.Friendlist, handler)`. Because we keep the vanilla window, we don't
block the open; we use it as the signal to fill the window from the cache at once. `IAddonLifecycle` on the
`FriendList` addon (`PostSetup`, `PreRequestedUpdate`, `PreDraw`, `PreFinalize`) gives the window-side hooks, the same
lifecycle Party Icons Evolved already uses on nameplates.

### Where the friend data lives

`InfoProxyFriendList.Instance()` holds what the server sent. Each `CharacterData` entry has:

| Field | Meaning |
|---|---|
| `ContentId`, `AccountId` | Stable ids: the cache key is `ContentId`. |
| `NameString`, `HomeWorld` | Name and home world. |
| `State` | Online status flags (`Online`, `AnotherWorld`, party flags, pending approval). |
| `CurrentWorld`, `Location` | Where they are now (world, territory). |
| `Job` | **Current** job only. Its level is not here but in the window's rows (below). |
| `GrandCompany`, `ClientLanguage`, `Languages` | As shown in the vanilla list. |
| `Group` | Vanilla group marker (`Star`, `Circle`, ... `Club`), 7 in total. |

The window itself draws from `FriendListNumberArray` / `FriendListStringArray` (per row: status, job and GC icons,
**level of the current job**, name, activity, FC name, status text). `InfoProxyCommonList` also has `IndexData`, `FilterGroup`, `SortGroup` and
`ApplyFilters()`, which look like the game's own display order and filter **(to verify)**.

### Why the list arrives 10 at a time

The friend list proxy is a *page* proxy (`InfoProxyPageInterface`: `AddPage`, `NextRequestId`, `CurrentRequestId`).
The client asks the server for one page, waits for the answer, then asks for the next. The page size of about 10 is
what you see in game; ClientStructs doesn't name it. So the 3 to 4 seconds for 100+ friends is a chain of round trips
to the server. Whether some pages are slower because the server looks up friends on other data centres is unknown;
Phase 0 measures time per page to find out.

**What we won't do:** request pages in parallel or ahead of the game. That's traffic the normal client never sends,
which risks the account and goes against Dalamud's plugin rules. Pearlbook hides the wait with a cache instead.

### Can we check only a friend's online status?

Possibly. ClientStructs documents `AgentFriendlist.RequestFriendInfo(contentId)` as "Triggers a network packet send to
get the requested friend's online info", next to an `AgentFriendlist.StatusRequestContentId` field. That looks like a
single-friend status check the vanilla client already has, but we don't yet know when the client sends it, what comes
back, or how often the server accepts it **(to verify)**. If Phase 0 confirms it, it's how capabilities 2 and 4 get
fast. If not, status comes from the full refresh plus the passive signals below.

**Can we ask for a chosen batch of 10?** Not as far as ClientStructs shows. The only bulk request is the full list
itself (`InfoProxyFriendList.RequestData()`, no arguments): the server sends its pages in its own order, the order
friends were added, and the client can't pick who goes in a page. The only request that names friends is
`RequestFriendInfo`, one friend per call. Building our own request with 10 chosen friends would mean sending a packet
the game never sends, which we've ruled out. So the smart order (capability 4) is a short queue of single
`RequestFriendInfo` calls for the top friends, one after another: the agent keeps a single `StatusRequestContentId`,
which suggests the game handles one such request at a time **(to verify)**.

**Passive signals (no requests at all):** a friend in your party (`GroupManager`), near you (`IObjectTable`,
`Character.IsFriend`), sending or receiving a tell (`IChatGui`), or in a member list you open (FC, linkshell). Each of
these proves "online now" the moment we see it.

### Where job levels come from (search)

The friend list gives each friend's current job and that job's level (the window's rows), but nothing about their
other jobs. Every refresh is therefore a sighting of one job. Sources for the rest:

1. **What Pearlbook sees while you play.** The friend list itself (current job and level). Party members carry job and level (`GroupManager`, as Party Icons Evolved
   reads it). Nearby players show their current job and level (`IObjectTable`). Every sighting is stored per friend
   per job, with the date. This only knows jobs you've seen them on.
2. **Lodestone, one friend at a time, as a last resort.** A character's public Lodestone page lists every job's
   level. Pearlbook reads it only when you ask about one specific friend (a "Look up levels" entry in the right-click
   menu, or from a search result where that friend's level for the job is unknown), and only when the game itself
   can't give the answer. Never for the whole list, never in the background, never on a schedule. A lookup is one
   search for the character plus one page read, and the result is cached for days, so asking again reuses it.
   Lodestone updates with some delay, and some players may hide their profile **(to verify)**.

## 2. Approach

1. **Cache.** Every time the game receives friend pages, store each friend by `ContentId`: name, worlds, job, status,
   location, the time we saw it, plus Pearlbook's own data (groups, levels seen, played-together score). One JSON
   file per local character in the plugin config folder (`IDalamudPluginInterface.GetPluginConfigDirectory()`).
2. **Instant open.** When the agent opens, fill the vanilla window straight from the cache, already sorted. Rows that
   the server hasn't confirmed yet show as not yet confirmed (dimmed status). As pages arrive, rows update in place.
3. **Row safety.** Vanilla actions (Send Tell, Invite, Remove Friend) act on a row. A wrong mapping between our
   display order and the game's entries could aim "Remove Friend" at the wrong person. So either we drive the game's
   own order (option A below), or every action resolves the friend by `ContentId`, and a row the server hasn't
   confirmed yet doesn't offer actions.
4. **Display technique, decided in Phase 0:**
   - **A.** Re-order the proxy's entries (`CharData`) in place after the last page, the way the game itself applies
     its sort, so the window's rows and the game's actions stay aligned. Preferred. (Round 1 showed the rows follow
     `CharData`, not `IndexData`.)
   - **B.** Write the row arrays (`FriendListNumberArray` / `FriendListStringArray`) ourselves from the cache, and map
     clicks back by `ContentId`.
5. **Extra controls on the vanilla window.** Column headers, group tabs and a search field as native nodes built with
   FFXIVClientStructs (the technique from Party Icons Evolved), with clicks through Dalamud's `IAddonEventManager`.
   Our own entries in the vanilla right-click menu through `IContextMenu` (already used in Party Icons Evolved).
   A native text field is the hardest part; if it proves too fragile, search starts as a `/pearlbook` command.

## 3. Phases

Each phase ends with a release on the testing channel and a short list of what to check in game.

### Phase 0: Research build

A research build (0.0.x) with a debug window (`/pearlbook`) and no behaviour changes, published as a testing-only
entry in `repo.json`. Results so far: [PHASE0-FINDINGS.md](PHASE0-FINDINGS.md). It answers:

- Page size and time per page; total time to the last page with your real list.
- Whether `InfoProxyFriendList` keeps its entries after the window closes, and after a zone change.
- When the vanilla client sends `RequestFriendInfo`, what it fills in, and whether repeated calls are answered.
- How rows map to entries: `IndexData`, the row arrays, and which index the right-click menu uses.
- Whether vanilla sorting is done on the client after the last page.
- What the proxy's `TimeStamps` and name buffers hold (possibly the date a friend was added, or group names).

How: the recorder polls the proxy every frame (entry count, request ids, sort and filter) and every friend's fields
every 50 ms, listens to the agent and addon lifecycle and the right-click menu, and captures the window's rows next
to the proxy's entries and index 3 seconds after the last page. The only request it can send is one
`RequestFriendInfo`, when the player presses its button, at most once per 10 seconds. "Copy report" puts a Markdown
report on the clipboard, with friends shown as F001, F002, ... unless names are turned on.

Output: a findings note in `docs/`, the choice between display options A and B, and verified API notes added to the
`dalamud-plugin` skill.

### Phase 1: Instant list (capability 1)

- Cache, written as pages arrive, per local character.
- Fill the vanilla window from the cache when it opens; target under 100 ms from key press to full list.
- Unconfirmed rows dimmed; actions only on confirmed rows (or resolved by `ContentId`).
- First open with no cache: vanilla behaviour, and the cache fills.

### Phase 2: Faster online status (capability 2)

- Passive signals mark friends online at once.
- If Phase 0 confirmed `RequestFriendInfo`: check at most the top 10 friends per open, one at a time in priority
  order, each waiting for the previous answer, paced no faster than the vanilla client (pace set from Phase 0
  measurements). A friend checked in the last few minutes, or already confirmed by a passive signal, is skipped.
- "Last checked" and "last seen online" per friend.

### Phase 3: Table sorting (capability 3)

- Column headers on the vanilla window: name, current job, home world, current world, status, group.
- Click to sort, click again to reverse; a key and a `/pearlbook sort <column>` command for keyboard use.
- Sort order remembered per character.

### Phase 4: Smart refresh order (capability 4)

- Played-together score: time in the same party, tells exchanged, duties together, decaying over a few weeks.
- Used to order per-friend status checks (Phase 2) and as a "Recent" sort.
- Honest limit: the server's page order can't be changed. Without `RequestFriendInfo`, the score only changes what
  you see first, not what the server answers first.

### Phase 5: Groups (capability 5)

- Unlimited named groups with colour and icon; a friend can be in several.
- Add or remove from the vanilla right-click menu (Pearlbook submenu).
- Group tabs or a filter on the window; the vanilla 7 markers are shown and can be imported as groups.

### Phase 6: Job and level search (capability 6)

- Query syntax: `WAR 80+`, `warrior >= 80`, `healer 100 online`, combining job, level, status, group and world.
- Data from sightings. Friends whose level for the searched job is unknown are listed separately, each with a
  Lodestone lookup you start yourself, one friend at a time.
- Results shown as a filter on the list.

### Later: controller support

Cursor and D-pad navigation for the new headers, tabs and search, following the vanilla window's focus rules.

## 4. Risks

| Risk | Mitigation |
|---|---|
| Game patches move agent ids, array layouts or offsets. | Keep to Dalamud services where possible; check after each patch (`reference/game-updates.md` in the skill); fail safe by leaving the vanilla window untouched when something doesn't match. |
| An action hits the wrong friend because display and game order differ. | Option A, or resolve every action by `ContentId`; no actions on unconfirmed rows; unit tests for the mapping. |
| `RequestFriendInfo` isn't a status check, or the server limits it. | Phase 2 falls back to the full refresh plus passive signals. |
| Lodestone changes its pages or limits requests. | Only one friend at a time, on your request, cached for days; search still works from sightings without it. |
| Native controls on a vanilla window are fiddly. | Build them one at a time, behind settings; commands as a fallback for every control. |

## 5. Repository layout and release

- `Pearlbook/`: the plugin (`Pearlbook.csproj`, `Dalamud.NET.Sdk` 15.0.0, .NET 10).
- `Pearlbook.Tests/`: game-free logic (sorting, search parsing, scoring, cache merge) as a plain `net10.0` xUnit project.
- `.github/workflows/`: `build.yml` and `release.yml` from the skill's templates.
- Releases go on this repository; the entry in `EvolvedXIV/releases/repo.json` is updated by Claude directly (no
  `RELEASES_TOKEN`).

## 6. Decisions

- **Lodestone (2026-12-03):** allowed only for one friend at a time, on request, and only when the game can't give
  the answer. Never to refresh the whole list or many friends.
- **Network use:** keep it light. No extra bulk requests; single-friend checks capped per open.
- **License (2026-12-03):** MIT: anyone can build on it, as long as they keep the copyright and license notice.
