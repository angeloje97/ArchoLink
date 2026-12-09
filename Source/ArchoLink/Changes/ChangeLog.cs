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
    /// <summary>Which related actions a redo brings back.</summary>
    public enum RedoMode
    {
        /// <summary>Just this action. Not allowed while its parent is undone.</summary>
        Only,
        /// <summary>Its undone parent (and grandparents) first, then this action.</summary>
        WithParent,
        /// <summary>The whole group: the top parent, then every undone action under it, oldest first.</summary>
        Group,
    }

    /// <summary>An undo or redo stopped because the game changed since; retrying with force overwrites.</summary>
    public class ChangeConflictException : McpToolException
    {
        public ChangeConflictException(string message) : base(message) { }
    }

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
            record.ParentId = FindParent(real)?.Id ?? 0;
            Add(record);
            Announce(record);
            return record;
        }

        /// <summary>
        /// The applied action that created something these changes depend on (e.g. the "create policy
        /// 'Winter'" action for edits to Winter), or null. The newest such action wins.
        /// </summary>
        ChangeRecord FindParent(List<Change> changes)
        {
            var needs = new HashSet<string>(changes.SelectMany(c => c.DependsOnKeys ?? Enumerable.Empty<string>()));
            // A change that creates the thing it touches isn't a child of anything for that thing.
            needs.ExceptWith(changes.Select(c => c.CreatesKey).Where(k => k != null));
            if (needs.Count == 0) return null;
            return records.LastOrDefault(r => r.Kind == ChangeKind.Action && !r.Undone &&
                                              r.Changes.Any(c => c.CreatesKey != null && needs.Contains(c.CreatesKey)));
        }

        /// <summary>The actions grouped directly under this one, oldest first.</summary>
        public List<ChangeRecord> Children(ChangeRecord parent) =>
            records.Where(r => r.Kind == ChangeKind.Action && r.ParentId == parent.Id && r.Id != parent.Id).ToList();

        /// <summary>Every action under this one (children, their children...), oldest first.</summary>
        public List<ChangeRecord> Descendants(ChangeRecord parent)
        {
            var result = new List<ChangeRecord>();
            var seen = new HashSet<int> { parent.Id };
            var queue = new Queue<ChangeRecord>(new[] { parent });
            while (queue.Count > 0)
                foreach (ChangeRecord child in Children(queue.Dequeue()))
                    if (seen.Add(child.Id)) { result.Add(child); queue.Enqueue(child); }
            return result.OrderBy(r => r.Id).ToList();
        }

        /// <summary>The parent action, or null if it has none or it dropped out of the log.</summary>
        public ChangeRecord Parent(ChangeRecord r) => r.ParentId > 0 ? Find(r.ParentId) : null;

        /// <summary>Ancestors from the top of the group down to the direct parent.</summary>
        public List<ChangeRecord> Ancestors(ChangeRecord r)
        {
            var result = new List<ChangeRecord>();
            var seen = new HashSet<int> { r.Id };
            for (ChangeRecord p = Parent(r); p != null && seen.Add(p.Id); p = Parent(p))
                result.Insert(0, p);
            return result;
        }

        /// <summary>
        /// Undoes an action: the given id, or the most recent applied one. If it has child actions
        /// (see <see cref="ChangeRecord.ParentId"/>), the applied ones are undone first, newest first, all
        /// as one step. Logs one Undo entry pointing at the action and returns it.
        /// </summary>
        public ChangeRecord Undo(int? actionId, bool force, string tool, string source)
        {
            ChangeRecord target = actionId.HasValue
                ? GetAction(actionId.Value)
                : records.LastOrDefault(r => r.Kind == ChangeKind.Action && !r.Undone)
                  ?? throw new McpToolException("There is nothing to undo.");

            if (target.Undone)
                throw new McpToolException($"Action #{target.Id} is already undone. Use redo to apply it again.");

            List<ChangeRecord> steps = Descendants(target).Where(r => !r.Undone).OrderByDescending(r => r.Id).ToList();
            steps.Add(target);
            RunSteps(steps, after: false, force, "undo");

            int others = steps.Count - 1;
            var record = NewRecord(ChangeKind.Undo, tool, source,
                $"Undid #{target.Id}: {target.Summary}{Linked(others)}");
            record.RefId = target.Id;
            record.GroupIds = steps.Select(r => r.Id).ToList();
            Add(record);
            Announce(record);
            return record;
        }

        /// <summary>
        /// Re-applies an undone action: the given id, or the one undone most recently. Logs one Redo entry.
        /// <paramref name="mode"/> picks which related actions come along (see <see cref="RedoMode"/>);
        /// null means <see cref="DefaultRedoMode"/>.
        /// </summary>
        public ChangeRecord Redo(int? actionId, RedoMode? mode, bool force, string tool, string source)
        {
            ChangeRecord target;
            if (actionId.HasValue)
            {
                target = GetAction(actionId.Value);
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

            RedoMode m = mode ?? DefaultRedoMode(target);
            List<ChangeRecord> steps = RedoSteps(target, m);
            if (steps.Count == 0)
                throw new McpToolException($"Action #{target.Id} is not undone, and nothing related to it is either, so there is nothing to redo.");

            RunSteps(steps, after: true, force, "redo");

            int others = steps.Count(r => r.Id != target.Id);
            var record = NewRecord(ChangeKind.Redo, tool, source,
                $"Redid #{target.Id}: {target.Summary}{Linked(others)}");
            record.RefId = target.Id;
            record.GroupIds = steps.Select(r => r.Id).ToList();
            Add(record);
            Announce(record);
            return record;
        }

        /// <summary>
        /// What redo does when no mode is given: an action whose parent is undone comes back with its
        /// parent (it may not make sense alone, e.g. edits to a deleted policy); anything else comes back alone.
        /// </summary>
        public RedoMode DefaultRedoMode(ChangeRecord target) =>
            Ancestors(target).Any(a => a.Undone) ? RedoMode.WithParent : RedoMode.Only;

        /// <summary>The redo modes that make sense for this action right now, for buttons and menus.</summary>
        public List<RedoMode> RedoModes(ChangeRecord target)
        {
            var modes = new List<RedoMode>();
            bool parentUndone = Ancestors(target).Any(a => a.Undone);
            if (target.Undone && !parentUndone) modes.Add(RedoMode.Only);
            if (target.Undone && parentUndone) modes.Add(RedoMode.WithParent);
            // The whole group, if that would bring back more than the options above.
            ChangeRecord root = Ancestors(target).FirstOrDefault() ?? target;
            int groupCount = new[] { root }.Concat(Descendants(root)).Count(r => r.Undone);
            int otherCount = modes.Count > 0 ? RedoSteps(target, modes[0]).Count : 0;
            if (groupCount > otherCount) modes.Add(RedoMode.Group);
            return modes;
        }

        /// <summary>The actions a redo in this mode would re-apply, in the order it applies them.</summary>
        public List<ChangeRecord> RedoSteps(ChangeRecord target, RedoMode mode)
        {
            List<ChangeRecord> ancestors = Ancestors(target);
            switch (mode)
            {
                case RedoMode.Only:
                    if (!target.Undone) return new List<ChangeRecord>();
                    ChangeRecord undoneParent = ancestors.LastOrDefault(a => a.Undone);
                    if (undoneParent != null)
                        throw new McpToolException(
                            $"Action #{target.Id} depends on #{undoneParent.Id} ({undoneParent.Summary}), which is undone. " +
                            "Redo it with its parent (mode with_parent) or the whole group (mode group).");
                    return new List<ChangeRecord> { target };
                case RedoMode.WithParent:
                    var steps = ancestors.Where(a => a.Undone).ToList();
                    if (target.Undone) steps.Add(target);
                    return steps;
                case RedoMode.Group:
                    ChangeRecord root = ancestors.FirstOrDefault() ?? target;
                    return new[] { root }.Concat(Descendants(root)).Where(r => r.Undone).OrderBy(r => r.Id).ToList();
                default:
                    throw new ArgumentOutOfRangeException(nameof(mode));
            }
        }

        /// <summary>Changes at or above this count also leave a letter listing them, not just a message.</summary>
        const int LetterThreshold = 10;

        /// <summary>
        /// Tells the player what an AI tool just did (issue #10): a top-left message, plus a letter for big
        /// actions. Only for changes made by the AI; the player's own clicks in the log window need no notice.
        /// </summary>
        static void Announce(ChangeRecord r)
        {
            if (r.Source != "AI" || !Notifications.Notify.AutomaticEnabled) return;
            try
            {
                string text = $"{r.Summary} (#{r.Id}, undo from the change log in the mod settings)";
                Notifications.Notify.Message(text);
                if (r.Kind == ChangeKind.Action && r.Changes.Count >= LetterThreshold)
                {
                    var lines = r.Changes.Take(40).Select(c => $"- {c}").ToList();
                    if (r.Changes.Count > 40) lines.Add($"...and {r.Changes.Count - 40} more (see the change log).");
                    Notifications.Notify.Letter(r.Summary,
                        $"Your AI assistant made {r.Changes.Count} changes (#{r.Id}):\n\n{string.Join("\n", lines)}\n\n" +
                        "You can undo them from Options > Mod settings > ArchoLink > Open change log.");
                }
            }
            catch (Exception e)
            {
                Log.Warning($"[ArchoLink] Couldn't show a notification: {e.Message}");
            }
        }

        static string Linked(int others) =>
            others == 0 ? "" : $" (and {others} linked action{(others == 1 ? "" : "s")})";

        /// <summary>
        /// Undoes (after = false) or redoes (after = true) several actions in order, as one step: each is
        /// checked right before it runs, and if one can't run, the ones already done are put back.
        /// </summary>
        void RunSteps(List<ChangeRecord> steps, bool after, bool force, string verb)
        {
            var done = new List<ChangeRecord>();
            try
            {
                foreach (ChangeRecord step in steps)
                {
                    ThrowIfUnavailable(step.Changes, verb, step);
                    if (!force) ThrowIfConflicts(step, expectAfter: !after, verb);
                    SetAll(step.Changes, after);
                    step.Undone = !after;
                    done.Add(step);
                }
            }
            catch
            {
                for (int i = done.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        SetAll(done[i].Changes, !after);
                        done[i].Undone = after;
                    }
                    catch (Exception e) { Log.Warning($"[ArchoLink] Couldn't put #{done[i].Id} back: {e.Message}"); }
                }
                throw;
            }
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

        static void ThrowIfUnavailable(IEnumerable<Change> changes, string verb, ChangeRecord action = null)
        {
            var reasons = changes.Select(c => c.Unavailable).Where(r => r != null).Distinct().ToList();
            if (reasons.Count > 0)
                throw new McpToolException(
                    $"Can't {verb}{(action != null ? $" #{action.Id}" : "")}: {string.Join("; ", reasons)}. Nothing was changed.");
        }

        static void ThrowIfConflicts(ChangeRecord action, bool expectAfter, string verb)
        {
            string conflicts = Conflicts(action, expectAfter);
            if (conflicts != null)
                throw new ChangeConflictException(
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

        static string GameTimeNow() => GameDates.Now();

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
