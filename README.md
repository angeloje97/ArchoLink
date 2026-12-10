# ArchoLink

A RimWorld 1.7 mod that will host an MCP server so AI agents can manage the work tab, schedules, and policies.

## Connecting any AI app

The easiest way: open **Options > Mod settings > ArchoLink**, press **Copy setup prompt**, and paste it
into the AI app you use (Claude, ChatGPT, Codex or any app that can use a local MCP server). The prompt
has the live server address and walks the AI through connecting, step by step, without it needing to
poke around your PC. The settings page also shows whether the server is running and which apps have
connected; opening `http://localhost:7470/health` in a browser should show `"status": "ok"`.

Tip: use your AI app's live voice mode while you play, so you can talk to it without leaving the game.

## Connecting Claude Code

When RimWorld starts with ArchoLink enabled, the mod runs an MCP server at
`http://localhost:7470/mcp`. Only programs on this PC can reach it. The in-game page under
**Options > Mod settings > ArchoLink** shows the server status, lets you change the port, and has a
button that copies the connect command. Add it to Claude Code once:

```powershell
claude mcp add --transport http --scope user archolink http://localhost:7470/mcp
```

Then, with RimWorld running and a colony loaded, start Claude Code and ask something like
"list my colonists and their work priorities". Run `/mcp` inside Claude Code to check that it's connected.

### Claude desktop app (Chat tab)

Connectors in the Claude app are called from Anthropic's servers, which can't reach `localhost`. Use a
plugin instead: its MCP server is started on your PC by the desktop app (it runs
`npx -y mcp-remote http://localhost:7470/mcp`, so Node.js must be installed). The settings page has a
**Save plugin file** button that writes `archolink-plugin.zip` to the Desktop, and a prompt you can give
Claude to build the same file. Upload it under Settings > Plugins > Browse plugins > Add > Upload plugin.
The plugin also covers the Code tab, so don't add both the plugin and the `claude mcp add` entry.

The settings page shows these steps as collapsible per-app sections. To add another app, add an entry
to `ConnectGuides.All` in `Source/ArchoLink/Connect/ConnectGuides.cs`.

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
| `find_policies_by_items` | Policies that allow all the given items, and those that forbid all of them |
| `list_colonists_by_policy` | Colonists following one policy |
| `list_colonists_by_item` | Colonists whose policy allows an item, and those whose policy forbids it |
| `create_policy` | New policy (game defaults, or a copy of another). Logged and undoable |
| `edit_policy` | Rename, allow/forbid items or categories, special filters, apparel hit points and quality, drug settings. Logged and undoable |
| `delete_policy` | Deletes a policy, moving its followers to a replacement. Undo restores the policy and its followers |
| `assign_policy` | Assigns a policy to a list of colonists (or all). Logged and undoable |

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

## How the folder is laid out

```
ArchoLink/
  About/About.xml          The mod's ID card: name, packageId, supported versions. Required.
  1.7/Assemblies/          Compiled DLLs for RimWorld 1.7. The game loads every DLL here.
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
```

Other folders you may add later: `Defs/` (XML game data), `Patches/` (XML edits to other defs),
`Languages/English/Keyed/` (translatable UI strings), `Textures/`.

RimWorld reads the version folder that matches the running game (`1.7/`) plus the mod root, so
when 1.8 comes out you can add a `1.8/Assemblies/` next to it.

## Building

RimWorld 1.7 runs on .NET 10, so you need the .NET 10 SDK:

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

Then start RimWorld, open **Mods**, enable **ArchoLink**, and restart when asked. With
Development mode on (Options), open the debug log and look for `[ArchoLink] MCP server listening at http://localhost:7470/mcp`.
