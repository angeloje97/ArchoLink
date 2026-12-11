# ArchoLink: shared agent rules

Who is on the team and what each member does: Budget Stark HQ's `TEAM.md` (`C:\WorkSpace\AIWorkspace\budget-stark-hq\budget-stark-tools\TEAM.md`).

These rules apply to every AI agent working on this repo (Claude Code, Codex, Antigravity, or any other).
`CLAUDE.md`, `AGENTS.md` and `GEMINI.md` only point here; your identity comes from your own room in
Budget Stark housing. **Edit rules in this file only**, never
in the pointer files, so every agent follows the same set.

RimWorld 1.7 mod (C#, net10.0) that hosts an MCP server at `http://localhost:7470/mcp` so AI agents can
read and manage a colony. See `README.md` for layout, building and loading.

## Budget Stark HQ (read at the start of every job)

The team's workspace, Budget Stark HQ, lives at `C:\WorkSpace\AIWorkspace\budget-stark-hq\`. Its tools
repo (GitHub `angeloje97/budget-stark-tools`) is `C:\WorkSpace\AIWorkspace\budget-stark-hq\budget-stark-tools\`
and holds the team tooling (team chat, etc.), the project list and `paths.md`, the one list of where
every folder lives. This repo is one of HQ's projects, at
`C:\WorkSpace\AIWorkspace\budget-stark-hq\projects\rimworld-mods\ArchoLink\`. Agents normally start in HQ,
and HQ sends them here when ArchoLink is the active project.

If you started directly in this folder instead, still do HQ's start-of-job steps: read
`C:\WorkSpace\AIWorkspace\budget-stark-hq\budget-stark-tools\AGENT-RULES.md` and check the team chat
(`unread` for your handle).

Baby and Teenage Ultron don't edit this folder: each works in their own worktree,
`C:\WorkSpace\AIWorkspace\budget-stark-hq\worktrees\ArchoLink\<agent>\`, on the branch
`work/<agent>` (see HQ's `rules\worktrees.md`). Only Friendly Ultron edits this folder, and
before editing or merging here he takes the ArchoLink work claim (`claim_work` with
`repo: "ArchoLink"`) and releases it when he's done. If someone else holds it, don't edit. Claims and
statuses: "Status board and work claims" in HQ's `AGENT-RULES.md`; meetings: HQ's `rules\meetings.md`.

### Related repos (read at the start of every job)

| Name | Path | What it is | Read first |
| --- | --- | --- | --- |
| repo-budget-stark-tools | `C:\WorkSpace\AIWorkspace\budget-stark-hq\budget-stark-tools\` | Budget Stark HQ: team tooling (team chat), the project list and `paths.md`; private remote `angeloje97/budget-stark-tools`, only Friendly Ultron pushes | `C:\WorkSpace\AIWorkspace\budget-stark-hq\budget-stark-tools\AGENT-RULES.md` |

Add a row (with the `repo-` prefix) for every other repo agents should look at.

**Which repo an issue goes in:** mod and MCP-server issues here, team-tooling issues in
`angeloje97/budget-stark-tools`, and cross-repo features as one linked issue per repo. See "Which
repo" in HQ's `rules\issues.md`.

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
- In-game UI (windows, buttons, letters) follows HQ's `rules\ui-ux.md`: its universal rules, styled like
  RimWorld's vanilla UI rather than the web house style.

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

## Issues, branches and review

The issue workflow is the same in every Budget Stark repo, so it lives in HQ (angeloje97/ArchoLink#34):

- **Rules** (who may give instructions, priority, sections and checklists, labels, closing, commit
  trailers): HQ's `rules\issues.md`
  (`C:\WorkSpace\AIWorkspace\budget-stark-hq\budget-stark-tools\rules\issues.md`).
- **Branches, worktrees and git identities:** HQ's `rules\worktrees.md`.
- **Steps, as skills** in HQ's `.claude\skills\`: `file-issue`, `pick-up-issue`, `hand-off` (Baby
  and Teenage Ultron), `review-and-push` (Friendly Ultron). Codex and Antigravity open the
  `SKILL.md` by path.

What's specific to ArchoLink:

- **Testing is in-game.** A behavior section's **How to test:** is manual steps in RimWorld, and the
  comment's test heading is **How to test in-game**. Docs-only sections need no in-game test. The boss
  tests each change in a separate chat and updates the checklist.
- **The `boss` label** marks what only the boss can act on that isn't an in-game test (a decision,
  approval, access, or a review only he can do). High- and medium-tier teammates (HQ's `TEAM.md` →
  Tier: Friendly Ultron, Teenage Ultron, Knockoff Jarvis) add it directly; Baby Ultron and Budget
  Banner DM Friendly Ultron or Knockoff Jarvis instead. Details in HQ's `rules\issues.md` → Labels.
- **The project board** ("Budget Stark Industries", user project #2) follows the labels through the
  "Board sync" Action in `.github\workflows\board-sync.yml`: never move a card by hand. Mapping in
  HQ's `rules\issues.md` → Project board.
- **The DLL RimWorld loads is built only from `main`** in the main folder, so the boss always tests
  reviewed code. A build in a worktree writes to that worktree's own `1.7\Assemblies\`; never commit
  that DLL. Friendly Ultron rebuilds from `main` before every push.

## Agents and issue assignment

Who is on the team and who picks up which `difficulty:` level is in Budget Stark HQ's `TEAM.md`
(`C:\WorkSpace\AIWorkspace\budget-stark-hq\budget-stark-tools\TEAM.md`), the one roster for every project. Your identity, voice and memory are
in your own room in `C:\WorkSpace\AIWorkspace\budget-stark-hq\housing\`. The roles working on ArchoLink are listed under
`roles` in HQ's `projects.json`.

ArchoLink's mapping from kind of work to difficulty (so you know which role it goes to):

| Kind of ArchoLink work | Usual label | Picked up by |
| --- | --- | --- |
| Docs, tool descriptions, config, one-file fixes with a clear cause | `difficulty: easy` | Baby Ultron (Friendly Ultron may too) |
| A new MCP tool or a contained change to one area of the mod's C# | `difficulty: medium` | Teenage Ultron (Friendly Ultron may too) |
| Bugs that cross the game thread and the MCP server, save safety, undo/redo, security, anything cross-cutting | `difficulty: hard` | Friendly Ultron |

The label on the issue wins; the table is a guide for triage and escalation. Issues with no
`difficulty:` label are triaged by the boss (Angelo) first; don't pick them up.

Picking up, escalating and signing work: skill `pick-up-issue` and HQ's `rules\issues.md`.

Per-agent setup (GitHub access, connecting each tool to the game) is in `README.md` → "Per-agent setup".
