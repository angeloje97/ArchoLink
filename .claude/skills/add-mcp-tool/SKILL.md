---
name: add-mcp-tool
description: Use whenever you add or change an ArchoLink MCP tool (anything registered with server.AddTool in Source/ArchoLink/Tools). It walks through deciding whether the tool changes game state and, if it does, wiring it into the change log so every change is logged, saved with the colony, and can be undone and redone.
---

# Adding an ArchoLink MCP tool

ArchoLink promises the player that **every change an AI makes to their colony is logged and can be
undone**. A tool that edits the game without going through the change log breaks that promise
silently, so follow these steps for every new or changed tool.

## 1. Decide: does the tool change game state?

It **changes state** if, after it runs, anything in the game or the save file is different: a work
priority, schedule, policy, zone, bill, draft status, a colonist's assignment, a designation, a mod
setting stored in the save, and so on. Reading, describing, counting and screenshots do not.

When in doubt, treat it as changing state.

Every `McpTool` must set `ReadOnly` (the server refuses to start otherwise):

- `ReadOnly = true` for tools that only read. Nothing else to do; skip to step 4.
- `ReadOnly = false` for tools that change anything. Continue with step 2.

## 2. Model each edit as a `Change`

A `Change` (`Source/ArchoLink/Changes/Change.cs`) is one small edit with a before and an after value,
for example "James Scotti: Cooking, 3 -> 1". An action that touches 35 items in a policy is one
action holding 35 changes; the log window shows it collapsed with a [+] to expand.

Write a `Change` subclass per kind of edit (or reuse an existing one). Look at
`WorkPriorityChange` in `Source/ArchoLink/Tools/WorkTools.cs` as the reference. Each subclass needs:

- A **public parameterless constructor** (RimWorld uses it when loading the save).
- **Saved fields only of safe kinds**: ids as strings, Defs via `Scribe_Defs`, plain values via
  `Scribe_Values`. Do not save a `Pawn`/`Thing` reference; save its `ThingID` and look it up
  lazily, so the log still loads after the colonist dies or leaves. Keep a display name too.
- `Label`, `BeforeText`, `AfterText`, `CurrentText`: short human-readable text.
- `Unavailable`: null, or why the target can't be changed now ("X is dead", "policy was deleted").
- `IsAt(bool after)`: does the game currently hold the after (or before) value?
- `SetTo(bool after)`: write the after (or before) value. It must fully restore the old state when
  given `false`. If one edit needs several game calls, do them all here.
- `ExposeData()`: save/load every field above.

If the change creates something later actions will edit (a policy, a zone), override `CreatesKey`;
if it edits something that may have been created earlier, override `DependsOnKeys` with the same key
(see `PawnLookup.PolicyKey`). The change log then groups those edits under the creating action.

Capture the **before value from the game at the moment the tool runs**, inside `MainThread.Run`.

If the edit creates or deletes something (a new policy, a zone) rather than changing a value, the
Change must store enough to recreate it on undo (or remove it on redo). If that is not possible,
stop and ask the user before shipping a tool whose effect can't be undone.

## 3. Apply through the change log

Inside the tool's `MainThread.Run`, validate all arguments first and throw `McpToolException`
(nothing changed yet) on any problem. Then:

```csharp
ChangeRecord record = ChangeLog.Require().Apply(
    "your_tool_name",                       // the MCP tool name
    $"Set 3 schedule hours for {name}",     // one-line summary for the log
    changes);                               // List<Change>
if (record == null) { /* everything was already set: nothing changed or logged */ }
return record.ToJson(includeChanges: true); // include record.Id so the AI can undo it
```

Never write to the game yourself in a mutating tool: `Apply` writes the changes, drops no-ops,
rolls back if a write throws halfway, and records the action. One tool call = one `Apply` = one
undoable action.

In the tool's `Description`, say that the change is logged and can be undone with `undo`.

## 4. Register and document

- Register the tool in `ArchoLinkStartup` (`Source/ArchoLink/ArchoLinkMod.cs`).
- Add a row to the tools table in `README.md`.
- Build: `dotnet build Source/ArchoLink.sln -c Release`. RimWorld must be restarted to load it.

## 5. Test in the game (mutating tools)

With a colony loaded: call the tool, then `get_change_log`, `undo`, `redo`. Open
**Options > Mod settings > ArchoLink > Open change log** and check the entry, its expanded changes,
and its Undo/Redo button. Change the same setting by hand and check that `undo` reports a conflict.
Save, reload, and check the log is still there and undo still works.
