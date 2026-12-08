# ArchoLink

A RimWorld 1.7 mod that will host an MCP server so AI agents can manage the work tab, schedules, and policies.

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

Tools so far (read-only):

| Tool | What it does |
| --- | --- |
| `list_colonists` | Colonist names, ids, drafted state, current activity |
| `get_colonist_info` | One colonist in depth: backstory, traits, skills/passions, mood and thoughts, needs, health, gear, policies |
| `take_screenshot` | Captures the game window as an image. Always listed, but only captures while **Archotech Vision** is ticked in the mod settings (off by default); otherwise it says it's disabled |
| `get_work_priorities` | The Work tab: every colonist's priority per work type (optional `colonist` filter) |

### How the server works

- `Source/ArchoLink/Mcp/McpServer.cs` is a small MCP server over HTTP. Claude Code POSTs one JSON-RPC
  message per request (`initialize`, `tools/list`, `tools/call`) and gets the answer back. It knows
  nothing about RimWorld, so it can be tested outside the game.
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
cmd /c mklink /J "B:\Steam\steamapps\common\RimWorld\Mods\ArchoLink" "C:\WorkSpace\Rimworld Mods\ArchoLink"
```

Then start RimWorld, open **Mods**, enable **ArchoLink**, and restart when asked. With
Development mode on (Options), open the debug log and look for `[ArchoLink] MCP server listening at http://localhost:7470/mcp`.
