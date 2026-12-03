# Pearlbook

A faster friend list for FINAL FANTASY XIV, with extra capabilities. Pearlbook is a [Dalamud](https://github.com/goatcorp/Dalamud)
plugin that keeps the game's own Friend List window, opened the usual way, and makes it load instantly, sort like a
table, remember groups and find the right person for a job.

> **Status: Phase 0 research build.** It changes nothing in the game yet: it records how the vanilla Friend List
> loads, so the features are built on what the game really does. The plan is in [docs/PLAN.md](docs/PLAN.md).

## Why

The vanilla Friend List has two problems for anyone with a long list:

1. **It's slow to open.** Friends arrive from the server in batches of about 10, in the order they were added, and
   the chosen sorting is only applied at the end. With 100+ friends that is 3 to 4 seconds of waiting every time.
2. **It can't really be sorted.** There is one sort dropdown, with no table columns: you can't sort by current job,
   by home world and by name in turn.

## What Pearlbook will do

In order of priority:

| # | Capability | How |
|---|---|---|
| 1 | **Open instantly.** The full list shows in under 100 ms. Only the very first open is slower, while the cache fills. | A local cache of your friend list, shown at once and then updated as the server's answer comes in. |
| 2 | **Update online status as fast as possible.** | The game's own refresh, plus faster per-friend checks if the game allows them, plus signs we already see (a friend in your party, nearby, or sending you a tell). |
| 3 | **Sort by column:** name, current job, home world, current world, status, group. | Clickable column headers added to the vanilla window. |
| 4 | **Refresh the people you play with first.** | A local "played together" score from party time and tells, used to pick who gets checked first. |
| 5 | **Real groups,** with a name, colour and icon, and more than the vanilla 7 markers. | Stored locally, managed from the right-click menu. |
| 6 | **Search every friend by job and level,** e.g. `WAR 80+`. | Levels Pearlbook has seen while you play (party, nearby). For a single friend you pick, it can read their public Lodestone page. |

Pearlbook keeps the vanilla window, so keyboard and controller navigation, the right-click menu and the HUD layout
keep working. Keyboard comes first; full controller support follows later.

## What the game allows (the honest part)

- **Pearlbook never sends the server anything the game wouldn't.** The batches of 10 come from how the client asks
  the server for the list: one page at a time, each waiting for the previous answer. Pearlbook doesn't request pages
  faster or in parallel; it hides the wait with the cache instead.
- **The cache can be out of date for a moment.** A cached friend shows their last known status, marked as not yet
  confirmed, until the game's refresh reaches them.
- **The friend list only knows each friend's current job and its level.** Levels for their other jobs come from what
  Pearlbook sees while you play (the friend list, your party, people nearby). Lodestone is only read for one friend at a time, when you ask, and only
  if the game can't tell us. Pearlbook never reads Lodestone for the whole list.
- **The 200-friend cap and the missing "last online" time are server limits.** Pearlbook can't change those, but it
  records when *it* last saw each friend online.

## Installing (once released)

1. In game, type `/xlsettings`, open **Experimental**, and add this to **Custom Plugin Repositories**:
   `https://raw.githubusercontent.com/EvolvedXIV/releases/main/repo.json`
2. Type `/xlplugins`, search for **Pearlbook** and install it.
3. Open the Friend List the way you always do: the Social menu, your keybind, or `/friendlist`.

## Your data

Everything Pearlbook stores (the cache, groups, levels seen, "played together" scores) stays in your Dalamud plugin
config folder, per character. Nothing is uploaded. A Lodestone lookup only happens when you ask for one friend,
and only reads that friend's public character page.

## Building

Requires the .NET 10 SDK and a Dalamud dev install (API level 15).

```bash
dotnet build Pearlbook.sln -c Release
dotnet test Pearlbook.Tests -c Release
```

## License

[MIT](LICENSE): you're free to build on Pearlbook, as long as you keep the copyright and license notice.
