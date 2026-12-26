# Fleet Presets 1.0.0.0

New standalone Dalamud API 15 plugin by Roxyz0501. Windows x64 offline checks on 2026-12-27 JST. AutoRetainer is a runtime IPC dependency. No third-party plugin DLLs, game assets or user data are distributed.

## Reproduction and coverage

Run `dotnet clean FleetPresets/FleetPresets.csproj -c Release` and `./package.ps1` on a Windows installation with the API 15 development files and assets. Locked restore and nonincremental Release build completed with zero warnings or errors. Tests passed 5,338 assertions.

- 286 batch assertions cover provider order, inactive and missing slots, duplicate names and IDs, blacklisted characters, subset selection, all four positions, settings conflicts, failed and silently rejected writes, readback, undo, valid plans, percentages and unchanged records. A stale target cancels the whole proposal before submission. A transport failure stops subsequent writes and never triggers automatic replay.
- 60 persistence and language selection assertions cover the 60-second interval, three generations, damaged primary and fallback, retry, mutual exclusion, reentrant edit, flush and shutdown. 101 edits produced one 50-byte commit. Three idle periods and reverted edits produced no writes. Six normal changes wrote 300 logical bytes, one recovery wrote 50, three staged failures plus one retry wrote 200 staged bytes. These are logical bytes, not device measurements. There is no transaction log. Changes to the dependency are one-shot IPC operations owned by that plugin.
- 1,328 localization assertions cover 78 resources in seven languages, language switching, fallback and stable labels. First run uses IClientState.ClientLanguage then IDalamudPluginInterface.UiLanguage then English. There is no separate launcher language accessor in the SDK in use.
- 3,664 native ImGui assertions cover glyphs in four Noto Sans CJK faces, two tabs, edit and confirmation in seven languages at 1000×690 and 840×585, column and tab overflow, example button, individual exclusion and cancellation. Two shared tab sources were byte-compared with the project templates.

## Data access

Two synthetic characters with four submarines and three retainers each. Counts and bytes below are measured in the detached IPC fixture, using compact UTF-8 JSON for payload size. Routing parameters and two live status probes before apply are excluded. The offline fixture simulates both probes with one guard. No remote calls or business database writes.

| Operation | Data reads | Read bytes | Writes | Written bytes |
| --- | ---: | ---: | ---: | ---: |
| Initial load | 3 | 2,965 | 0 | 0 |
| 100 cached previews on each tab | 0 | 0 | 0 | 0 |
| Apply 8 submarine changes and verify | 4 | 3,754 | 2 | 1,869 |
| Apply 4 retainer changes and verify | 6 | 5,892 | 4 | 627 |
| Submit an empty selection | 0 | 0 | 0 | 0 |

Targets are zero reads on navigation, at most one registry, roster and detail read per refresh, one fresh read pass and one verification pass per submission. A submarine submission omits the retainer details pass. The provider only exposes whole collections or individual records. Whole-record write actions require full fresh objects. Each changed submarine owner receives one action. Each changed retainer requires one action. Calls run serially on the framework thread. One pending submission is allowed, without polling. Only projected settings, the current preview and one undo set per tab are kept in memory. Logout resets the editor.

## Separate installed-contract checks

The installed AutoRetainer 4.6.2.37 API objects and Dalamud call gates were exercised with synthetic services, not live player data. The production adapter, planner and editor passed 31 additional local assertions, including six ships across two owners, two retainers, exclusion, undo and 10,000 idle ticks without roster reads. Round-trips retained unrelated serialized properties across a 49-key character snapshot and a 14-key retainer snapshot. The provider excludes a legacy hand-in field and regenerates nested retainer creation frames. Its setter uses whole records. No bespoke dependency code or private fixture is needed to build.

Live game rendering, the live provider's write and subsequent disk-save cycle, automatic plan overrides and actual voyages or ventures were not tested. No installed DLLs or game settings were changed.

## Package

The four entries are FleetPresets.dll, FleetPresets.json, LICENSE and images/icon.png. Original 512×512 PNG. Source and package URLs, assembly version, API, author, content digests and package membership were checked. The ZIP is 106,888 bytes with SHA-256 `D2DD196C2A0C07F9BF808A71AE783D1AAE4AEA03805A45D2AABF59BC5E516583`.
