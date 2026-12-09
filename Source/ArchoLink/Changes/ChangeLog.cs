using System;
using System.Collections.Generic;
using System.Linq;
using ArchoLink.Mcp;
using RimWorld;
using UnityEngine;
using Verse;

namespace ArchoLink.Changes
{
    /// <summary>
    /// The colony's history of changes made through ArchoLink, with undo and redo.
    /// There is one per game; it lives in <see cref="ArchoLinkGameComponent"/> and is saved with the save file.
    ///
    /// Every method here touches game state, so call it on the main thread only
    /// (inside MainThread.Run from a tool, or from a window's GUI code).
    ///
    /// How undo stays safe: before undoing, each change checks that the game still holds the value
    /// the action wrote. If the player (or a later action) changed it since, that is a conflict and the
    /// undo stops and says what differs, unless force is set. Redo does the same check the other way.
    /// </summary>
    public class ChangeLog : IExposable
    {
        /// <summary>Oldest entries are dropped past this, so the save file doesn't grow forever.</summary>
        public const int MaxRecords = 1000;

        List<ChangeRecord> records = new List<ChangeRecord>();
        int nextId = 1;

        /// <summary>Oldest first.</summary>
        public IReadOnlyList<ChangeRecord> Records => records;

        /// <summary>The change log of the loaded game, or null at the main menu.</summary>
        public static ChangeLog ForCurrentGame => Current.Game?.GetComponent<ArchoLinkGameComponent>()?.ChangeLog;

        /// <summary>Like ForCurrentGame, but throws a tool error when no game is loaded.</summary>
        public static ChangeLog Require() =>
            ForCurrentGame ?? throw new McpToolException("No colony is loaded. Load a save or start a new game first.");

        public ChangeRecord Find(int id) => records.FirstOrDefault(r => r.Id == id);

        /// <summary>
        /// The one way for a tool to change the game. Writes every change's after value, logs the action
        /// and returns it. Changes that would do nothing (the game already has that value) are dropped;
        /// if nothing is left, nothing is logged and null is returned.
        /// If writing fails halfway, the changes already written are put back before the error is rethrown.
        /// </summary>
        public ChangeRecord Apply(string tool, string summary, IEnumerable<Change> changes, string source = "AI")
        {
            List<Change> real = changes.Where(c => c.Unavailable != null || !c.IsAt(true)).ToList();
            ThrowIfUnavailable(real, "change");
            if (real.Count == 0) return null;

            SetAll(real, after: true);

            var record = NewRecord(ChangeKind.Action, tool, source, summary);
            record.Changes = real;
            Add(record);
            return record;
        }

        /// <summary>
        /// Undoes an action: the given id, or the most recent applied one. Logs an Undo entry pointing at it
        /// and returns that entry.
        /// </summary>
        public ChangeRecord Undo(int? actionId, bool force, string tool, string source)
        {
            ChangeRecord target = actionId.HasValue
                ? GetAction(actionId.Value)
                : records.LastOrDefault(r => r.Kind == ChangeKind.Action && !r.Undone)
                  ?? throw new McpToolException("There is nothing to undo.");

            if (target.Undone)
                throw new McpToolException($"Action #{target.Id} is already undone. Use redo to apply it again.");

            ThrowIfUnavailable(target.Changes, "undo");
            if (!force) ThrowIfConflicts(target, expectAfter: true, "undo");

            SetAll(target.Changes, after: false);
            target.Undone = true;

            var record = NewRecord(ChangeKind.Undo, tool, source, $"Undid #{target.Id}: {target.Summary}");
            record.RefId = target.Id;
            Add(record);
            return record;
        }

        /// <summary>
        /// Re-applies an undone action: the given id, or the one undone most recently. Logs a Redo entry.
        /// </summary>
        public ChangeRecord Redo(int? actionId, bool force, string tool, string source)
        {
            ChangeRecord target;
            if (actionId.HasValue)
            {
                target = GetAction(actionId.Value);
                if (!target.Undone)
                    throw new McpToolException($"Action #{target.Id} is not undone, so there is nothing to redo.");
            }
            else
            {
                // The most recently undone action that is still undone.
                target = records.AsEnumerable().Reverse()
                    .Where(r => r.Kind == ChangeKind.Undo)
                    .Select(r => Find(r.RefId))
                    .FirstOrDefault(a => a != null && a.Undone)
                    ?? throw new McpToolException("There is nothing to redo.");
            }

            ThrowIfUnavailable(target.Changes, "redo");
            if (!force) ThrowIfConflicts(target, expectAfter: false, "redo");

            SetAll(target.Changes, after: true);
            target.Undone = false;

            var record = NewRecord(ChangeKind.Redo, tool, source, $"Redid #{target.Id}: {target.Summary}");
            record.RefId = target.Id;
            Add(record);
            return record;
        }

        /// <summary>Text for a conflict check, without changing anything. Null when there is no conflict.</summary>
        public static string Conflicts(ChangeRecord action, bool expectAfter)
        {
            var lines = action.Changes
                .Where(c => c.Unavailable == null && !c.IsAt(expectAfter))
                .Select(c => $"{c.Label} is now {c.CurrentText} (expected {(expectAfter ? c.AfterText : c.BeforeText)})")
                .ToList();
            return lines.Count == 0 ? null : string.Join("; ", lines);
        }

        ChangeRecord GetAction(int id)
        {
            ChangeRecord r = Find(id) ?? throw new McpToolException($"There is no entry #{id} in the change log.");
            if (r.Kind != ChangeKind.Action)
                throw new McpToolException(
                    $"#{id} is an {r.Kind.ToString().ToLowerInvariant()} entry, not an action. " +
                    $"Undo or redo the action it refers to, #{r.RefId}.");
            return r;
        }

        static void ThrowIfUnavailable(IEnumerable<Change> changes, string verb)
        {
            var reasons = changes.Select(c => c.Unavailable).Where(r => r != null).Distinct().ToList();
            if (reasons.Count > 0)
                throw new McpToolException($"Can't {verb}: {string.Join("; ", reasons)}.");
        }

        static void ThrowIfConflicts(ChangeRecord action, bool expectAfter, string verb)
        {
            string conflicts = Conflicts(action, expectAfter);
            if (conflicts != null)
                throw new McpToolException(
                    $"Can't {verb} #{action.Id}: the game changed since. {conflicts}. " +
                    $"Nothing was changed. Call {verb} again with force=true to {verb} anyway, " +
                    "which overwrites those values.");
        }

        /// <summary>Writes every change, or none: on failure the ones already written are put back.</summary>
        static void SetAll(List<Change> changes, bool after)
        {
            var done = new List<Change>();
            try
            {
                foreach (Change c in changes)
                {
                    c.SetTo(after);
                    done.Add(c);
                }
            }
            catch
            {
                RollBack(done, after);
                throw;
            }

            // Read every value back. If the game (or another mod) didn't keep one, report it instead of
            // claiming success, and put everything back so the log never holds an action that isn't in effect.
            var notKept = changes.Where(c => !c.IsAt(after)).ToList();
            if (notKept.Count > 0)
            {
                string details = string.Join("; ", notKept.Select(c =>
                    $"{c.Label} is {c.CurrentText} (wanted {(after ? c.AfterText : c.BeforeText)})"));
                RollBack(done, after);
                throw new McpToolException(
                    $"The game didn't keep the new values: {details}. Another mod may be overriding them. " +
                    "Nothing was changed.");
            }
        }

        static void RollBack(List<Change> done, bool after)
        {
            for (int i = done.Count - 1; i >= 0; i--)
            {
                try { done[i].SetTo(!after); }
                catch (Exception e) { Log.Warning($"[ArchoLink] Couldn't roll back '{done[i].Label}': {e.Message}"); }
            }
        }

        ChangeRecord NewRecord(ChangeKind kind, string tool, string source, string summary) => new ChangeRecord
        {
            Id = nextId++,
            Kind = kind,
            Tool = tool,
            Source = source,
            Summary = summary,
            GameTime = GameTimeNow(),
            RealTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
        };

        void Add(ChangeRecord record)
        {
            records.Add(record);
            if (records.Count > MaxRecords)
                records.RemoveRange(0, records.Count - MaxRecords);
        }

        static string GameTimeNow()
        {
            try
            {
                Map map = Verse.Find.CurrentMap ?? Verse.Find.AnyPlayerHomeMap;
                Vector2 longLat = map != null ? Verse.Find.WorldGrid.LongLatOf(map.Tile) : Vector2.zero;
                return GenDate.DateFullStringWithHourAt(Verse.Find.TickManager.TicksAbs, longLat);
            }
            catch
            {
                return null;
            }
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref nextId, "nextId", 1);
            Scribe_Collections.Look(ref records, "records", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                records ??= new List<ChangeRecord>();
                records.RemoveAll(r => r == null);
            }
        }
    }
}
