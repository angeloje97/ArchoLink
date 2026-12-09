# ArchoLink: shared agent rules

These rules apply to every AI agent working on this repo (Claude Code, Codex, or any other).
`CLAUDE.md` and `AGENTS.md` only say who you are and point here. **Edit rules in this file only**, never
in the pointer files, so every agent follows the same set.

RimWorld 1.7 mod (C#, net10.0) that hosts an MCP server at `http://localhost:7470/mcp` so AI agents can
read and manage a colony. See `README.md` for layout, building and loading.

## Coding conventions

- C# in `Source/ArchoLink/`, namespace `ArchoLink` plus the folder (`ArchoLink.Tools`, `ArchoLink.Changes`,
  `ArchoLink.Mcp`). One concern per file; related tools share a file or folder under `Tools/`.
- Match the existing style: 4-space indent, braces on their own line, `PascalCase` for types and members,
  `camelCase` for locals and private fields, `///` summary comments on public types written in plain
  English for a reader new to RimWorld modding.
- Log through RimWorld's `Log.Message/Warning/Error` with an `[ArchoLink]` prefix.
- Text sent to the AI goes through `PlainText.Plain(...)` to strip RimWorld's rich-text tags.
- Game data may only be touched on the main thread: wrap game access in `MainThread.Run(...)`.
- Throw `McpToolException` for errors the AI should read; validate everything before changing anything.
- The owner is new to RimWorld modding: explain modding concepts plainly in comments, docs and replies.

## MCP tool conventions

- Tools live in `Source/ArchoLink/Tools/` and are registered in `ArchoLinkStartup`
  (`Source/ArchoLink/ArchoLinkMod.cs`). Add each new tool to the tools table in `README.md`.
- **Every MCP tool that changes game state must go through the change log.** Set `ReadOnly = false`
  on it, describe each edit as a `Change` subclass, and apply them with `ChangeLog.Apply(...)` so the
  action is logged in the save and can be undone/redone. Never write to the game directly from a
  tool. Read-only tools set `ReadOnly = true`. Follow the `add-mcp-tool` skill
  (`.claude/skills/add-mcp-tool/SKILL.md`; read the file if your tool has no skills) whenever you add or
  change a tool.
- In-game notifications (messages and letters, via `Notifications/Notify`) are not colony state: they
  don't go through the change log. Changes made through `ChangeLog.Apply` are announced automatically.
- A tool that a setting can switch off stays registered and returns a clear message when off (the
  Archotech Vision pattern in `take_screenshot`), because clients don't re-fetch the tool list.
- A tool's `Description` must match what it actually does: defaults, limits, units and side effects.
  Update it whenever behavior changes.

## Save safety

- Removing ArchoLink must not break a save. Keep mod data in ArchoLink's own `GameComponent` /
  `WorldComponent` (like the change log in `ArchoLinkGameComponent`), not in comps, hediffs or other
  def-backed objects attached to pawns or things. At most a harmless "could not find class" warning
  may appear when the mod is gone.
- Adding ArchoLink to an existing save must work: treat missing data as empty.
- Save ids and Defs, not live object references, so data still loads after a pawn dies or leaves.

## Dev workflow

- Build with `dotnet build Source/ArchoLink.sln -c Release` (needs the .NET 10 SDK). The DLL goes
  straight into `1.7/Assemblies/`.
- RimWorld must be restarted to load a new DLL. `scripts\restart-archolink.bat` restarts RimWorld and
  the Claude app and waits for the MCP server (see "Restarting after a new build" in `README.md`).
- New or renamed tools also need the AI app to reconnect (restart it) before they show up.

## Issues

Bugs and feature requests for ArchoLink are tracked in GitHub Issues on `angeloje97/ArchoLink`.

### Priority

- Before starting work, check open issues with `gh issue list`.
- Work on open bugs first. Only continue with planned feature work once the open bugs are handled.

### Sections and status checklist

- Split every issue into sections, one per distinct fix, behavior, or sub-feature.
- Give each section this checklist:
  - [ ] Implemented
  - [ ] Tested
  - [ ] Validated
- Tick **Implemented** when the code for that section is done. Leave **Tested** and **Validated**
  unchecked: they are ticked during manual in-game testing.
  - Tested = a manual test has been run in-game.
  - Validated = the section is confirmed working as expected.
- Use this format for every new issue you create, and add it to existing open issues (edit the body
  with `gh issue edit N --body-file ...`) when you next work on them.

Issue template:

```markdown
## Summary
<short description of the bug or feature>

## Section 1: <name>
<what it should do / expected behavior>
- [ ] Implemented
- [ ] Tested
- [ ] Validated

## Section 2: <name>
<what it should do / expected behavior>
- [ ] Implemented
- [ ] Tested
- [ ] Validated
```

### Commits, labels and closing

- **Never close an issue yourself.** Issues are closed after testing, once every section is validated.
  In commit messages write `Refs #N`, never `Fixes #N` or `Closes #N` (those close the issue
  automatically).
- When you finish work on an issue, comment on it with what changed and how to test each section in-game.
- Add the label `ready for testing` once **every** section in the issue is implemented (create it first
  if it doesn't exist: `gh label create "ready for testing"`).
- AJ tests each change in a separate chat, ticks Tested/Validated, and either closes the issue or
  comments with what still needs fixing.
- If an issue comes back with new comments, remove the `ready for testing` label and address them.

## Agents and issue assignment

Two AI agents work on ArchoLink. Your identity is set in your own instructions file (`CLAUDE.md` or
`AGENTS.md`); everything else here applies to both.

- **Friendly Ultron** (senior engineer, stronger model) prioritises `difficulty: hard` and
  `difficulty: medium` issues, and can take anything.
- **Baby Ultron** (junior engineer, lighter model) picks up `difficulty: easy` issues and may take
  `difficulty: medium` ones.
- Bugs come before features for both.
- Issues with no `difficulty:` label are triaged by the boss (Angelo) first; don't pick them up.
- When you start an issue, comment "Picked up by [your name]" on it, e.g. "Picked up by Baby Ultron".
  Skip any issue the other agent has already picked up.
- If an issue turns out harder than its label, comment on it explaining why, relabel it to the right
  difficulty, and leave it for Friendly Ultron.

## Per-agent setup

Each agent needs its own access; set it up by hand, once per machine:

- **GitHub:** the `gh` CLI, signed in (`gh auth login`, or a fine-grained token for `angeloje97/ArchoLink`
  with Issues: read and write, Contents: read, plus Pull requests: read and write if it opens PRs).
  Check with `gh auth status`.
- **Claude Code:** reads `CLAUDE.md`. To talk to the running game, add the MCP server once:
  `claude mcp add --transport http --scope user archolink http://localhost:7470/mcp`.
- **Codex:** reads `AGENTS.md`. To talk to the running game, add the same URL as a streamable HTTP MCP
  server in its config (`~/.codex/config.toml`).
