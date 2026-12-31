# Fleet Presets 1.3.0.0

Standalone Dalamud API 15 plugin by Roxyz0501. Windows x64 offline checks on 2027-01-01 JST. AutoRetainer is a runtime IPC dependency. No third-party plugin DLLs, game assets or user data are distributed.

## Reproduction and coverage

Run `dotnet clean FleetPresets/FleetPresets.csproj -c Release` and `./package.ps1` on a Windows installation with the API 15 development files and assets. Locked restore and nonincremental Release build completed with zero warnings or errors. Tests passed 6,967 assertions.

- 434 batch assertions cover roster order, inactive and missing slots, duplicate names and IDs, blacklisted characters, subset selection, settings conflicts, failed and silently rejected writes, readback, undo and unchanged records. Saved plan checks include per-slot references, independent venture copies, no GUID in the venture IPC payload, preservation of progress, linked retainers, malformed plans, deletion and edits between preview and apply. A stale selection cancels the whole proposal before submission. A transport failure stops subsequent writes and never triggers automatic replay.
- 410 route code assertions cover the selected sea, point order, uppercase, lowercase, fullwidth letters, arrows, explicit two-letter stops, malformed input, unknown codes, repeated stops and the five-stop limit. Batch tests also cover OJ and JO, reuse by ordered IDs, duplicate names, refresh, omitted rows, busy state, conflicting plans or ships, ignored or failed registrations, and undo without deleting saved routes.
- 60 persistence and language selection assertions cover the 60-second interval, three generations, damaged primary and fallback, retry, mutual exclusion, reentrant edit, flush and shutdown. 101 edits produced one 50-byte commit. Three idle periods and reverted edits produced no writes. Six normal changes wrote 300 logical bytes, one recovery wrote 50, three staged failures plus one retry wrote 200 staged bytes. These are logical bytes, not device measurements. There is no transaction log. Changes to the dependency are one-shot IPC operations owned by that plugin.
- 1,651 localization assertions cover 97 resources in seven languages, language switching, fallback and stable labels. First run uses IClientState.ClientLanguage then IDalamudPluginInterface.UiLanguage then English. There is no separate launcher language accessor in the SDK in use.
- 4,412 native ImGui assertions cover glyphs in four Noto Sans CJK faces, edit and confirmation in seven languages at 1000×690 and 840×585, layout checks, individual exclusion and cancellation. Native clicks exercise both plan menus, selecting different plans by slot, replacing a selected plan and verifying previews across three characters. An additional preview in all seven languages covers new plans. Keyboard input and clicks test single-slot and all-slot OJ, changing sea, rejecting OO, reversing to JO and reusing an existing saved route. All three shared tab sources were compared byte for byte with the project templates.
- The Commands tab was checked in seven languages at both sizes. The tests inspect actual tab captions, stable IDs and order, the rendered command and localized description, and a single row with command, description and copy columns. Viewing the row did not write to the clipboard. Clicking its copy symbol produced exactly `/fleetpresets` once in each of the 14 cases. Clipboard callbacks were isolated from the operating system.
- The compiled plugin registered a single command, `/fleetpresets`. The handler toggled the window and had no argument-specific behavior. In separate tests with the installed game sheet and the missing-sheet fallback, switching to Settings and Commands, displaying 100 frames and reopening the window added zero IPC calls. The full lifecycle fixture including apply and undo used 42 simulated data reads and four writes per run. The first 1,000 hidden frames issued zero requests.

## Data access

Two synthetic characters with four submarines and three retainers each. Counts and bytes below are measured in the detached IPC fixture, using compact UTF-8 JSON for payload size. Routing parameters and two live status probes before apply are excluded. The offline fixture simulates both probes with one guard. No remote calls or business database writes.

| Operation | Data reads | Read bytes | Writes | Written bytes |
| --- | ---: | ---: | ---: | ---: |
| Roster snapshot alone | 3 | 2,965 | 0 | 0 |
| Initial load including five plans | 6 | 3,905 | 0 | 0 |
| 100 cached previews on each tab | 0 | 0 | 0 | 0 |
| Apply 8 submarine changes and verify | 4 | 3,754 | 2 | 1,869 |
| Apply 4 retainer changes and verify | 6 | 5,892 | 4 | 627 |
| Assign 7 voyage plans and verify | 6 | 5,023 | 2 | 2,346 |
| Assign 3 venture plans and verify | 7 | 7,514 | 3 | 648 |
| Create OJ and JO and assign to six ships | 6 | 5,334 | 3 | 2,505 |
| Submit an empty selection | 0 | 0 | 0 | 0 |

Targets are zero reads on navigation, one registry, roster and detail read per refresh, and one read of each applicable plan list. Only the plan lists used by submitted rows are rechecked before applying. One fresh snapshot and one verification pass are required. A submarine submission omits the retainer details pass. The provider exposes each saved plan list as one collection. Whole-record write actions require full fresh objects. Each changed submarine owner receives one action. Each changed retainer requires one action. Calls run serially on the framework thread. One pending submission is allowed, without polling. Only projected settings, the current catalogs and preview, and one undo set per tab are kept in memory. Refresh replaces the catalogs. Logout resets the editor.

The new-route fixture counts one batch registration and two owner writes. The installed adapter also needs two typed getter calls per candidate API type for a new route batch to confirm that the list is shared. On a matching provider these return references with no JSON transfer. A separate snapshot verifies registration before assigning any ships. Other plugin load contexts can cause extra conversions if the provider cannot be identified first. Existing route assignments skip this registration step. The map lookup is built from a single local sheet on first opening the editor and reused until unload. No network or file access is needed to parse codes.

## Separate installed-contract checks

The installed AutoRetainer 4.6.2.43 API objects and Dalamud call gates were exercised with synthetic services. The production adapter, planner and editor passed 101 additional local assertions, including six ships across two owners, two retainers, exclusion, undo and 10,000 idle ticks without roster reads. The GetConfig.SubmarinePointPlans, GetConfig.SubmarineUnlockPlans and GetConfig.SavedPlans payloads were exercised with installed API types. Saved venture GUIDs are omitted in transit. Tests checked task order, repetitions, completion behavior, independent clones, preservation of unrelated fields and stale plan rejection. The provider excludes a legacy hand-in field and regenerates nested retainer creation frames. Its setter uses whole records. No private fixture is needed to build.

The prior mapping check of the installed Japanese sheet covered 143 destinations on seven maps. All 2,926 ordered two-stop pairs on the same map round-tripped in that check. OJ on the first map is [15, 10]. A synthetic provider using the installed typed subscriber and channel preserved all current voyage points and return times across six assignments. A second API load context and a detached-list provider exercised type matching and rejection. New registrations depend on the public typed SubmarinePointPlans getter returning a shared mutable list. This is version dependent. When a new registration cannot be verified, no submarine settings are written. A plan can remain if later assignment fails.

Live game rendering, the live provider's write and subsequent disk-save cycle, automatic plan overrides and actual voyages or ventures were not tested. No installed DLLs or game settings were changed.

## Package

The four entries are FleetPresets.dll, FleetPresets.json, LICENSE and images/icon.png. Original 512×512 PNG. The build checks the Japanese and English listing structure and compares the source and ZIP manifest values for InternalName, AssemblyVersion, Punchline and Description using ordinal string equality. Source and package URLs, assembly version, API, author, content digests and package membership were checked. The ZIP is 128,924 bytes with SHA-256 `47B926C29BF51C671777E9B679FBFB1604AC27FB5A09A20B388D96D2D414B483`.
