# ArchoLink

A RimWorld 1.7 mod that hosts an MCP server so AI agents can manage the work tab, schedules, and policies.

## Connecting any AI app

The easiest way: open **Options > Mod settings > ArchoLink**, press **Copy setup prompt**, and paste it
into the AI app you use (Claude, ChatGPT, Codex or any app that can use a local MCP server). The prompt
has the live server address and your **connection key**, and walks the AI through connecting, step by
step, without it needing to poke around your PC. The settings page also shows whether the server is running and which apps have
connected; opening `http://localhost:7470/health` in a browser should show `"status": "ok"`.

Tip: use your AI app's live voice mode while you play, so you can talk to it without leaving the game.

### Connection key

Every request except `/health` must send `Authorization: Bearer <connection key>`; without it the server
answers 401 and RimWorld tells you an app was refused. The key is made on first run and kept in the mod
settings file (RimWorld's config folder, never in saves). The settings page shows it at the top, with
**Copy setup prompt**, **Copy key only**, **Show key** and **Make a new key**. A new key locks out every app
still using the old one until you give it a fresh setup prompt. Apps set up before the key existed must
be updated (for Claude Code: `claude mcp remove --scope user archolink`, then the command below).

### Security and trust model

- **This PC only:** the server opens its own sockets on `127.0.0.1` and `::1`, so nothing on the network can
  connect. (It doesn't use .NET's `HttpListener`, which on Windows listens on every address.)
- **No web pages:** the `Host` header must be `localhost`, `127.0.0.1` or `[::1]` (blocks DNS rebinding),
  and a browser `Origin` header must be a local page.
- **Key required:** other programs on this PC can't use the tools without the key you gave your AI apps.
- **What it doesn't protect against:** anything already running as you can read RimWorld's config folder,
  and so the key. Other RimWorld mods run inside the same game and can patch ArchoLink with Harmony, like
  any mod. Settings such as Archotech Vision are enforced inside the mod, so an AI app can't bypass them
  through the tools, but another mod could. Only install mods you trust.

## Connecting Claude Code

When RimWorld starts with ArchoLink enabled, the mod runs an MCP server at
`http://localhost:7470/mcp`. Only programs on this PC can reach it. The in-game page under
**Options > Mod settings > ArchoLink** shows the server status, lets you change the port, and has a
button that copies the connect command with your key filled in. Add it to Claude Code once:

```powershell
claude mcp add --transport http --scope user archolink http://localhost:7470/mcp --header "Authorization: Bearer <your key>"
```

Then, with RimWorld running and a colony loaded, start Claude Code and ask something like
"list my colonists and their work priorities". Run `/mcp` inside Claude Code to check that it's connected.

### Claude desktop app (Chat tab)

Connectors in the Claude app are called from Anthropic's servers, which can't reach `localhost`. Use a
plugin instead: its MCP server is started on your PC by the desktop app (it runs
`npx -y mcp-remote http://localhost:7470/mcp --header "Authorization:${AUTH_HEADER}"` with `AUTH_HEADER`
set to `Bearer <your key>` in the plugin's `env`, so Node.js must be installed; the header has no space
because the Claude app on Windows breaks arguments that contain spaces). The settings page has a
**Save plugin file** button that writes `archolink-plugin.zip` to the Desktop, and a prompt you can give
Claude to build the same file. Upload it under Settings > Plugins > Browse plugins > Add > Upload plugin.
The plugin also covers the Code tab, so don't add both the plugin and the `claude mcp add` entry.

The settings page shows these steps as collapsible per-app sections. To add another app, add an entry
to `ConnectGuides.All` in `Source/ArchoLink/Connect/ConnectGuides.cs`.

### Major-event feed

With **Tell AI apps about major events** ticked in the mod settings (on by default), ArchoLink notices
major events and pushes each one to every connected client over the event stream (`GET /mcp`) as a
JSON-RPC notification:

```json
{"jsonrpc":"2.0","method":"notifications/archolink/event","params":{
  "id":1765400000000001,"type":"threat","severity":"major","summary":"Raid","detail":"<letter text>",
  "gameDate":"5th of Jugust, 5501, 14h","time":"2026-12-10T21:30:00.0000000Z","map":"Colony"}}
```

- `type`: `threat` (raid and other threat letters; `major` for big threats, `minor` for small ones),
  `condition_started` / `condition_ended` (solar flare, toxic fallout, eclipse...; `detail` is the def name),
  `colonist_downed`, `colonist_killed` (with `pawns: [{id, name}]`).
- Detection polls game state about once a second of game time and never patches or changes the game.
  Loading a save doesn't replay old events.
- Clients that ignore the notification keep working as before. A client that was disconnected catches
  up with `get_recent_events(since_id)`: the last 100 events of this RimWorld session are kept in memory
  (`eventHistorySize` in the mod settings file), never in the save. Ids keep increasing across restarts.
- Waking an assistant when an event arrives is not part of the mod: that's the event-triggered runner in
  angeloje97/budget-stark-tools#35.

### When the tool list changes

The server tells connected clients when its tool list changes, using MCP's
`notifications/tools/list_changed`. It declares `tools.listChanged: true` on `initialize`, and pushes
the notification over the event stream each client opens with `GET /mcp`. Clients that support it
(Claude Code does) then fetch the new list on their own, with no restart. It fires when:

- a tool is added with `server.AddTool` or removed with `server.RemoveTool` while the server is running, or
- a tool's `IsEnabled` switch changes its answer, for example a tool tied to a mod setting. The server
  checks these about once a second; call `server.NotifyToolsChangedIfNeeded()` to tell clients right away.

It can't help with a **new build**: new or changed tool code is in the DLL, and RimWorld only loads a DLL
when it starts. Restarting RimWorld also drops the connection; see "Restarting after a new build" under Building.

Tools so far:

| Tool | What it does |
| --- | --- |
| `list_colonists` | Colonist names, ids, drafted state, current activity |
| `get_colonist_info` | One colonist in depth: when and how they joined, backstory, traits, skills/passions, mood and thoughts, needs, health, gear, policies |
| `take_screenshot` | Captures the game window as an image. Always listed, but only captures while **Archotech Vision** is ticked in the mod settings (off by default); otherwise it says it's disabled |
| `search_colonists` | Finds colonists by what they have or lack: age, traits, skills, passions, health, missing parts, mood, genes, gear, how/when they joined... |
| `notify_player` | Shows the player an in-game message (top-left) or letter. Can be turned off in the mod settings |
| `get_work_priorities` | The Work tab: every colonist's priority per work type (optional `colonist` filter) |
| `set_work_priorities` | Changes one colonist's Work tab priorities. Logged and undoable |
| `undo` | Undoes the latest change (or one by `actionId`). Refuses if the game changed since, unless `force` |
| `redo` | Re-applies the latest undone change (or one by `actionId`) |
| `get_change_log` | The colony's history of changes, newest first, with each action's individual changes |
| `list_policies` | Apparel, food, drug and reading policies with ids, the default, and how many colonists follow each |
| `get_policy` | One policy: allowed and forbidden items, special filters, followers; apparel hit point/quality limits; drug settings per drug; reading book effects |
| `get_player_context` | What the player is looking at, so "should I sell this?" resolves to the right thing. First match wins: the trade row under the mouse (or else the rows set to buy or sell), an open info card, the selection, then what the mouse was last over on the map or world map. Items come with quality, condition, stack size, market value and, in a trade, the trader's buy and sell prices; `source` says which one matched. For advice only: the description tells the AI never to trade unless asked. With nothing to point at, it suggests `take_screenshot` when Archotech Vision is on |
| `get_recent_events` | Recent major events (threats, game conditions, colonists downed or killed), with `since_id`, `types` and `limit` filters. See "Major-event feed" |
| `find_policies_by_items` | Policies that allow all the given items, and those that forbid all of them |
| `list_colonists_by_policy` | Colonists following one policy |
| `list_colonists_by_item` | Colonists whose policy allows an item, and those whose policy forbids it |
| `create_policy` | New policy (game defaults, or a copy of another). Logged and undoable |
| `edit_policy` | Rename, allow/forbid items or categories, special filters, apparel hit points and quality, drug settings. Logged and undoable |
| `delete_policy` | Deletes a policy, moving its followers to a replacement. Undo restores the policy and its followers |
| `assign_policy` | Assigns a policy to a list of colonists (or all). Logged and undoable |
| `get_colony_overview` | Storyteller and difficulty (threat scale, wealth-independent mode, permadeath, scenario), colony wealth by category with the current raid points, and the map (biome, hilliness, temperature, days passed, colonists) |
| `count_resources` | Stored amounts from the resource counter: named `defNames`, or silver, edible nutrition and the largest stocks |
| `get_def_info` | Live facts about any item or building from the game's definitions: description, market value, base stats, cost, research |
| `almanac_search` | Searches the Almanac's tips for the player's problem (best first). See "The Almanac Module" |
| `almanac_get` | One Almanac tip in full, with the tool to check each piece of game data it depends on |
| `archolink_boot` | The System Startup Phase: who the AI is in this colony (the active persona's briefing, stage, content level, the "data never bends" rule, example lines), where its memories are and how to use them, and a short colony summary. A neutral voice at the main menu or when the player hasn't allowed the AI identity. The AI is told to call it first, and every tool result reminds it after a load until it does. The player allows the behavior instructions first (bottom-right notice); until then it's neutral. See "AI identity, consent and memory" and "Permission for behavior-changing prompts" |
| `archolink_recall` | A few of the AI's memories for this colony that match some keywords (5 by default, at most 10) |
| `archolink_remember` | Stores a relationship, preference, goal or event memory in this colony's save. Not in the change log: it's the AI's notes, not colony state |

Policy tools live in `Source/ArchoLink/Tools/Policies/`. `PolicyKind.cs` hides the differences between
the four kinds (RimWorld stores each in its own database with its own classes), `PolicyChanges.cs`
holds the undoable changes, and `PolicyTools.cs` the tools. Only apparel policies have hit point and
quality limits in RimWorld; drug policies have per-drug settings instead of an item list.

### Change log, undo and redo

Every change an AI makes goes through `Source/ArchoLink/Changes/ChangeLog.cs`. A tool describes each
edit as a `Change` (before and after value), and `ChangeLog.Apply` writes them and records one
*action* in the log. `undo` restores the before values and adds an *undo* entry that points at the
action's id; `redo` does the opposite. Before undoing, each change checks the game still has the value
the action wrote, so an undo never silently overwrites something the player changed by hand.

The log is saved inside the colony's save file (by `ArchoLinkGameComponent`), keeps the latest 1000
entries, and can be viewed in game: **Options > Mod settings > ArchoLink > Open change log**. Actions
with many changes are collapsed; click **+** to see each one, and use the Undo/Redo buttons there.

Adding a tool? Read `CLAUDE.md` and the `add-mcp-tool` skill in `.claude/skills/` first.

### How the server works

- `Source/ArchoLink/Mcp/McpServer.cs` is a small MCP server over HTTP. Claude Code POSTs one JSON-RPC
  message per request (`initialize`, `tools/list`, `tools/call`) and gets the answer back. It also
  keeps a `GET /mcp` event stream open to each client for notifications (see above), and gives each
  client a session id (`Mcp-Session-Id`) that `DELETE /mcp` ends. It knows nothing about RimWorld, so it
  can be tested outside the game.
- `Source/ArchoLink/MainThread.cs`: requests arrive on background threads, but RimWorld's game data
  may only be touched from the game's main thread. Tools queue their work with `MainThread.Run(...)`,
  and a `GameComponent` runs the queue every frame (also while paused).
- `Source/ArchoLink/Tools/ColonyTools.cs` holds the tools. New tools go in `Tools/` and get registered
  in `ArchoLinkStartup` (in `ArchoLinkMod.cs`).

### The Almanac Module

The Almanac Module is ArchoLink's diagnostic playbook (issue #35). When a player asks for help, the AI
searches it (`almanac_search`), reads the best tip (`almanac_get`), checks the live game with the tools
the tip names (`get_colony_overview`, `count_resources`, `get_def_info`, the colonist tools), and
answers with the fix that fits this colony.

- **Where the tips live:** `Almanac/almanac.json` in the mod folder, so they ship with each release.
  Only entries with `status: "verified"` are used. The file is re-read when it changes, so no game
  restart is needed. A missing or broken file is logged once, and the two Almanac tools say it isn't
  available; the rest of the mod keeps working.
- **Search:** BM25 keyword ranking over each tip's title, questions and keywords, with a short synonym
  list, in plain C# (`Source/ArchoLink/Almanac/AlmanacIndex.cs`).
- **Facts come from the game:** an item or building's stats are read live from its definition
  (`get_def_info`), never copied into the JSON, so they match the player's version, DLCs and mods.

**Content pipeline:**
1. **Clearance Vision** notes from videos go in HQ's `warehouse\rimworld\`.
2. **Budget Banner** turns them into entries in BSI's own words in HQ's
   `research\games\2026-12-almanac-rimworld-entries.json`: merges duplicates, checks against the wiki
   and the current version, and adds `defs`, `diagnose_with`, versions and `status`.
3. **Knockoff Jarvis or the boss** test the risky tips in-game and mark them `verified`.
4. **HQ's almanac script** (budget-stark-tools#55) checks the entries file and loads only the verified
   entries into `Almanac/almanac.json`; an engineer reviews and commits that file here.
5. Only **verified** entries ship.

Content rules: everything in BSI's own words (no presenter scripts or long quotes); tips tagged with
game version and DLC; outdated tips marked `outdated`, not shipped. The schema is in the design file,
`research\games\2026-12-almanac-module-design.md` in HQ.

### AI personas

ArchoLink's AI speaks as a persona picked from how the colony plays (issues #41-#47). The first three
are **CLARENT** (companion, the default), **OSRIC** (ship mind) and **PRUDENCE** (overseer). Each has
an arc of stages, and colony facts are always reported correctly in every persona and stage: the
persona changes tone, never truth.

- **Data, not code** (#42): each persona is a `PersonaDef` in `1.7/Defs/PersonaDefs/` (other mods can
  add their own): name, boot briefing (with optional Dark and Unhinged variants), tone rules, stages
  with overlays and triggers, how it addresses people, event reactions, never-do rules, original sample
  lines and signal weights. A persona missing a required field is logged once as an `[ArchoLink]` error
  and skipped. Names live only in the Defs; no franchise names anywhere.
- **State** (#43): `Personas/PersonaState.cs`, saved in `ArchoLinkGameComponent` as Def names and
  numbers only. A score per persona (halving every 15 days), a switch when one reaches 20 and leads
  the active persona by 5, at most once per 5 days, and stage changes at most once per 3 days. Lock
  switches at once and holds; scores keep moving. Saves without persona data load the default. The
  rules are plain C# in `Personas/PersonaCore.cs`.
- **Signals** (#44, `Personas/PersonaSignals.cs`): each signal is a name the Defs weigh. Events:
  `tale_<TaleDef>` (tale log), `history_<HistoryEventDef>` (e.g. organ harvesting), `colonist_died`,
  `ai_use` (any tool call), `request_micromanage` / `request_threats` / `request_people` /
  `request_advice` (tool kinds), `ai_change` / `undo` / `redo` (change log), `feature_disabled`.
  Daily: `tech_<TechLevel>`, `meme_<MemeDef>`, `storyteller_<Def>`, `colony_day`, `features_off`,
  `persona_locked`, `colony_near_collapse`. Each stage's `advanceSignals` and `redeemSignals` use the
  same names.
- **Boot briefing** (#45): `archolink_boot`, plus a first line on every tool result such as
  `persona: OSRIC, stage 2 (Doubting), since day 42` (none when personas are off), and the
  connect-time instructions tell the AI to call `archolink_boot` first.
- **Letters** (#46): a letter in the new persona's voice when it switches or changes stage, unless
  personas or "Notify me about AI changes" are off.
- **Settings** (#47): "AI persona" in the mod settings: the master toggle, content level (Soft, Dark,
  Unhinged; Soft by default), and for the loaded colony, Auto or a lock to one persona.
- **Dev mode:** the debug actions menu has an ArchoLink group: show the persona state, add 25 to a
  persona's score, fire any signal, advance the stage now, skip cooldowns.

### AI identity, consent and memory

Issue #48, in `Source/ArchoLink/Identity/`. The state is saved in `ArchoLinkGameComponent` as
`identity`; saves without it load as "not asked yet" with no memories.

- **First-use warning:** each save asks once, when it loads, in a window that pauses the game and opens
  with "⚠ WARNING: This mod can change your AI's behavior." It explains that the assistant gets an
  in-game identity that may develop preferences and remember events, that ArchoLink's memories live in
  the save while the AI app may keep its own memory ArchoLink can't manage, and offers **Continue** or
  **Cancel**.
  - **Cancel:** no persona, no persona letters, no memories. `archolink_boot` gives a neutral voice; the
    game tools work as usual.
  - **Change it later:** "AI identity and memory" in the mod settings → **Review or change**.
- **System Startup Phase:** after every load, each tool result starts with a reminder to call
  `archolink_boot` until the AI does. Boot's `startup_phase` block tells it how to behave in this game,
  where its memories are, how to recall and record them, and the 3 most important recent ones.
- **Memory:** kept in the save, never shared between saves, at most 300 (the least important, oldest
  automatic ones go first).
  - **Recorded automatically:** major threats, colonist deaths, major game conditions, new colonists,
    and persona switches and stage changes. It doesn't record routine actions or downed colonists.
  - **Recorded by the AI:** relationships, preferences and goals, with `archolink_remember`.
  - **Recall:** `archolink_recall` returns only a few memories, best keyword match first, then
    importance and recency.
- **Player controls:** mod settings → **Open memories**: every memory with a **Forget** button, a
  switch to stop recording and using memories in this colony, and **Clear all memories** (asks first).

### Permission for behavior-changing prompts

Issue #49, in `Source/ArchoLink/Identity/PromptPermission.cs` and `Window_PromptPermission.cs`.
`archolink_boot`'s persona briefing and System Startup Phase change how the AI behaves, so they go out only
after the player allows them.

- **Notice:** the first time boot would send them, a notice opens in the bottom-right corner (it doesn't
  pause the game). **View the exact prompt** shows the JSON the AI would receive. **Deny this time**,
  **Allow this time** (that exact text, to one boot call), **Allow this session** (until a quit to the
  menu, another load, or a restart) or **Always allow** (saved in the mod settings until revoked).
- **Until the player answers** boot returns a neutral voice (`mode: awaiting_permission`, or
  `permission_denied` after a deny), and tool results carry no persona line the AI wasn't allowed to see.
  After an answer, the next tool result tells the AI to call boot again. After a persona change, it says a
  new briefing is available.
- **Threads:** the gate runs on the MCP server's thread after the game thread built boot's answer, so a
  request that times out never uses up an Allow this time.
- **Review and revoke:** mod settings → **Behavior-changing prompts**: the current permission with
  **Revoke**, and the last 10 prompts since RimWorld started (also those Always allow sent without a
  notice), each with what happened and a **View** button.

## How the folder is laid out

```
ArchoLink/
  About/About.xml          The mod's ID card: name, packageId, supported versions. Required.
  1.7/Assemblies/          Compiled DLLs for RimWorld 1.7. The game loads every DLL here.
  1.7/Defs/PersonaDefs/    The AI personas, as XML data.
  Almanac/almanac.json     The Almanac Module's verified tips (loaded by HQ's almanac script).
  scripts/restart-archolink.bat  Dev tool: restarts RimWorld and the Claude app so a new build loads.
  Source/
    ArchoLink.sln          Open this in Visual Studio or Rider.
    ArchoLink/
      ArchoLink.csproj     Builds ArchoLink.dll straight into 1.7/Assemblies.
      ArchoLinkMod.cs      Entry point code; starts the MCP server.
      MainThread.cs        Runs game reads/writes safely on RimWorld's main thread.
      Mcp/McpServer.cs     The MCP server itself.
      Changes/             Change log, undo/redo, and the log window.
      Compat/              Support for other mods (Better Pawn Control keeps its own copy of priorities).
      Connect/             Per-app connect tutorials on the settings page, and the plugin file maker.
      Tools/               The tools the AI can call.
      Almanac/             The Almanac Module: tip loading, search and its two tools.
      Personas/            AI personas: Def type, state and rules, signal collectors, archolink_boot.
      Identity/            Consent, the System Startup Phase and the AI's memories (#48).
```

Other folders you may add later: `Patches/` (XML edits to other defs),
`Languages/English/Keyed/` (translatable UI strings), `Textures/`.

RimWorld reads the version folder that matches the running game (`1.7/`) plus the mod root, so
when 1.8 comes out you can add a `1.8/Assemblies/` next to it.

## Building

RimWorld 1.7 runs on .NET 10, so you need the .NET 10 SDK. The build also compiles against the
Harmony mod's `0Harmony.dll` (`HarmonyDir` in the csproj, default the Workshop copy; override with
`-p:HarmonyDir=...`), which is never copied into the mod:

```powershell
winget install Microsoft.DotNet.SDK.10
```

Then:

```powershell
dotnet build Source/ArchoLink.sln -c Release
```

The project expects RimWorld at `B:\Steam\steamapps\common\RimWorld`. If it is somewhere else,
pass `-p:RimWorldDir="D:\path\to\RimWorld"`.

### Restarting after a new build

`scripts\restart-archolink.bat` is a dev tool for contributors. RimWorld only loads a new
`ArchoLink.dll` when it starts, and an AI client only sees the new tools after it reconnects, so the
script restarts both:

1. Closes the Claude desktop app (`claude.exe`) and RimWorld, each only if it's running. Closing
   `claude.exe` also ends any Claude Code sessions running in a terminal, and RimWorld is closed
   without saving, so save your colony first.
2. Starts RimWorld through Steam.
3. Waits (up to 10 minutes) until the MCP server answers on `localhost:7470`.
4. Starts the Claude desktop app, whether it's the Store-style packaged install or the regular
   installer. If it finds neither, it says so and you start Claude yourself.

Pass another port as the first argument if you changed it, e.g. `scripts\restart-archolink.bat 7471`.
It's written for the Claude desktop app, but it adapts easily to other AI clients: change
`CLIENT_EXE` and the `:start_client` section at the bottom of the script.

## Loading it in the game

RimWorld only sees mods inside its own `Mods` folder. Link this repo there once (run from an
admin-free PowerShell; a junction needs no special rights):

```powershell
cmd /c mklink /J "B:\Steam\steamapps\common\RimWorld\Mods\ArchoLink" "C:\WorkSpace\AIWorkspace\budget-stark-hq\projects\rimworld-mods\ArchoLink"
```

If the repo folder moves, remove the old link first (`cmd /c rmdir "B:\Steam\steamapps\common\RimWorld\Mods\ArchoLink"`
deletes only the link, not the files) and run the command again with the new folder. Budget Stark
HQ's `paths.md` lists where the repo lives now.

ArchoLink needs the **Harmony** mod (Steam Workshop 2009463077; most mod lists have it already) loaded
before it; the game's mod list warns if it's missing. ArchoLink uses it only to note which trade row
the mouse is over, for `get_player_context`.

Then start RimWorld, open **Mods**, enable **ArchoLink**, and restart when asked. With
Development mode on (Options), open the debug log and look for `[ArchoLink] MCP server listening at http://localhost:7470/mcp`.

## Per-agent setup

Each agent needs its own access; set it up by hand, once per machine:

- **GitHub:** the `gh` CLI, signed in (`gh auth login`, or a fine-grained token for `angeloje97/ArchoLink`
  with Issues: read and write and Contents: read; Friendly Ultron, and anyone pushing `poc/` branches,
  also needs Contents: read and write).
  Check with `gh auth status`.
- **Project board** ("Budget Stark Industries", https://github.com/users/angeloje97/projects/2):
  no agent needs board access. Labels are the source of truth and the "Board sync" Action moves the
  cards with the boss's `PROJECT_TOKEN` secret (angeloje97/budget-stark-tools#22), so every agent keeps
  the GitHub access above and never edits the board.

  | Agent | Board access needed | Optional, to read the board from the CLI |
  | --- | --- | --- |
  | Friendly Ultron, Budget Banner (Claude Code) | None | Classic token or `gh auth login`: add the `read:project` scope |
  | Teenage Ultron (Antigravity), Baby Ultron (Codex) | None | Same as above, in that tool's terminal |
  | Knockoff Jarvis (Claude chat app) | None | Reads the board in the browser, or through its GitHub connector |

  Projects permissions are separate from issue permissions: a fine-grained token can't reach a
  user-owned project at all, and a classic token needs `read:project` to read it (`project` to edit
  it, which no agent needs). Adding a scope is a change to that agent's access, so only the boss
  does it (`gh auth refresh -s read:project`). Verify with
  `gh project view 2 --owner angeloje97`: it prints the board's title instead of
  "Resource not accessible by personal access token".
- **Claude Code:** reads `CLAUDE.md`. To talk to the running game, add the MCP server once:
  `claude mcp add --transport http --scope user archolink http://localhost:7470/mcp`.
- **Codex:** reads `AGENTS.md`. To talk to the running game, add the same URL as a streamable HTTP MCP
  server in its config (`~/.codex/config.toml`).
- **Google Antigravity:** reads both `AGENTS.md` and `GEMINI.md`. Teenage Ultron's identity comes
  from his room (`housing\teenage-ultron\GEMINI.md`), not from this repo. Sign in to GitHub with `gh auth login`
  in Antigravity's terminal or use its GitHub integration. Keep medium issues well-scoped to fit the
  free plan; if work stalls, hand the issue back with a comment. Antigravity setup is documented here;
  don't automate it.
