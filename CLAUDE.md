# ArchoLink

RimWorld 1.7 mod (C#, net10.0) that hosts an MCP server at `http://localhost:7470/mcp` so AI agents can
read and manage a colony. See `README.md` for layout, building and loading.

## Rules

- **Every MCP tool that changes game state must go through the change log.** Set `ReadOnly = false`
  on it, describe each edit as a `Change` subclass, and apply them with `ChangeLog.Apply(...)` so the
  action is logged in the save and can be undone/redone. Never write to the game directly from a
  tool. Read-only tools set `ReadOnly = true`. Use the `add-mcp-tool` skill
  (`.claude/skills/add-mcp-tool/SKILL.md`) whenever you add or change a tool.
- Game data may only be touched on the main thread: wrap game access in `MainThread.Run(...)`.
- Throw `McpToolException` for errors the AI should read; validate everything before changing anything.
- Build with `dotnet build Source/ArchoLink.sln -c Release`. RimWorld must be restarted to load a new DLL.
- The owner is new to RimWorld modding: explain modding concepts plainly.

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
