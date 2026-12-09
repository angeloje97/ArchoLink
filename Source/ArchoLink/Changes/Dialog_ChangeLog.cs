using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace ArchoLink.Changes
{
    /// <summary>
    /// The change log window, opened from the ArchoLink mod settings. Newest entries first, as a tree:
    /// an action's [+] expands it to show its individual changes and the actions grouped under it
    /// (e.g. item edits under "Created apparel policy 'Winter'"), which have their own [+].
    /// Undo/Redo buttons act right here; Redo offers a menu when there is more than one way to redo.
    /// </summary>
    public class Dialog_ChangeLog : Window
    {
        const float RowHeight = 30f;
        const float ChangeRowHeight = 24f;
        const float ButtonWidth = 90f;
        const float Indent = 24f;

        readonly HashSet<int> expanded = new HashSet<int>();
        Vector2 scroll;

        /// <summary>One visible line: an entry of the log, or one change inside an expanded action.</summary>
        struct Line
        {
            public ChangeRecord Record;
            public Change Change; // null for a record line
            public int Depth;
            public float Height => Change == null ? RowHeight : ChangeRowHeight;
        }

        public override Vector2 InitialSize => new Vector2(1000f, 700f);

        public Dialog_ChangeLog()
        {
            doCloseButton = true;
            doCloseX = true;
            closeOnClickedOutside = false;
            absorbInputAroundWindow = true;
            draggable = true;
            resizeable = true;
        }

        public override void DoWindowContents(Rect inRect)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 35f), "ArchoLink change log");
            Text.Font = GameFont.Small;

            ChangeLog log = ChangeLog.ForCurrentGame;
            float top = 40f;
            if (log == null)
            {
                Widgets.Label(new Rect(0f, top, inRect.width, 30f), "Load a colony to see its change log. Each save has its own.");
                return;
            }

            GUI.color = Color.gray;
            Widgets.Label(new Rect(0f, top, inRect.width, 24f),
                $"{log.Records.Count} entries, saved with this colony. Changes made by AI assistants through ArchoLink appear here. " +
                "Click + to see what an action changed and the actions grouped under it.");
            GUI.color = Color.white;
            top += 30f;

            List<Line> lines = BuildLines(log);
            float viewHeight = lines.Sum(l => l.Height);
            var outRect = new Rect(0f, top, inRect.width, inRect.height - top - CloseButSize.y - 10f);
            var viewRect = new Rect(0f, 0f, outRect.width - 16f, Mathf.Max(viewHeight, outRect.height));

            if (lines.Count == 0)
            {
                Widgets.Label(outRect, "Nothing yet.");
                return;
            }

            Widgets.BeginScrollView(outRect, ref scroll, viewRect);
            float y = 0f;
            int recordIndex = 0;
            foreach (Line line in lines)
            {
                float h = line.Height;
                if (line.Change == null) recordIndex++;
                // Only draw lines that are on screen; the log can hold up to a thousand entries.
                if (y + h >= scroll.y && y <= scroll.y + outRect.height)
                {
                    var rect = new Rect(0f, y, viewRect.width, h);
                    if (line.Change == null)
                    {
                        if (recordIndex % 2 == 0) Widgets.DrawLightHighlight(rect);
                        DrawRecord(log, line.Record, line.Depth, rect);
                    }
                    else
                    {
                        DrawChange(line.Change, line.Depth, rect);
                    }
                }
                y += h;
            }
            Widgets.EndScrollView();
        }

        /// <summary>
        /// Top level: undo/redo entries and actions that aren't under a parent, newest first. Under an
        /// expanded action: its changes, then its child actions (oldest first), recursively.
        /// </summary>
        List<Line> BuildLines(ChangeLog log)
        {
            var lines = new List<Line>();
            foreach (ChangeRecord r in log.Records.Reverse())
            {
                bool nested = r.Kind == ChangeKind.Action && log.Parent(r) != null;
                if (!nested) AddRecord(log, r, 0, lines, new HashSet<int>());
            }
            return lines;
        }

        void AddRecord(ChangeLog log, ChangeRecord r, int depth, List<Line> lines, HashSet<int> path)
        {
            lines.Add(new Line { Record = r, Depth = depth });
            if (!expanded.Contains(r.Id) || !path.Add(r.Id)) return;
            foreach (Change c in r.Changes)
                lines.Add(new Line { Record = r, Change = c, Depth = depth + 1 });
            foreach (ChangeRecord child in log.Children(r))
                AddRecord(log, child, depth + 1, lines, path);
            path.Remove(r.Id);
        }

        void DrawRecord(ChangeLog log, ChangeRecord r, int depth, Rect rect)
        {
            float x = rect.x + 4f + depth * Indent;
            List<ChangeRecord> children = r.Kind == ChangeKind.Action ? log.Children(r) : new List<ChangeRecord>();

            // Expand/collapse toggle for actions with changes or children.
            if (r.Kind == ChangeKind.Action && (r.Changes.Count > 0 || children.Count > 0))
            {
                var toggle = new Rect(x, rect.y + 3f, 28f, 24f);
                bool open = expanded.Contains(r.Id);
                if (Widgets.ButtonText(toggle, open ? "-" : "+"))
                {
                    if (open) expanded.Remove(r.Id); else expanded.Add(r.Id);
                }
                TooltipHandler.TipRegion(toggle, open ? "Hide the details" : "Show every change and the actions grouped under this one");
            }
            x += 34f;

            // Undo / Redo button for actions.
            float textRight = rect.xMax;
            if (r.Kind == ChangeKind.Action)
            {
                var button = new Rect(rect.xMax - ButtonWidth - 4f, rect.y + 3f, ButtonWidth, 24f);
                DrawUndoRedoButton(log, r, children, button);
                textRight = button.x - 6f;
            }

            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(x, rect.y, 50f, RowHeight), $"#{r.Id}");
            x += 50f;

            var timeRect = new Rect(x, rect.y, 220f, RowHeight);
            GUI.color = Color.gray;
            Widgets.Label(timeRect, r.GameTime ?? r.RealTime);
            GUI.color = Color.white;
            TooltipHandler.TipRegion(timeRect, $"{r.GameTime}\nYour clock: {r.RealTime}\nBy: {r.Source} ({r.Tool})");
            x += 225f;

            var textRect = new Rect(x, rect.y, Mathf.Max(50f, textRight - x), RowHeight);
            string text = r.Summary;
            if (r.Kind == ChangeKind.Action)
            {
                text += $"  ({r.Changes.Count} change{(r.Changes.Count == 1 ? "" : "s")}";
                if (children.Count > 0) text += $", {children.Count} grouped action{(children.Count == 1 ? "" : "s")}";
                text += ")";
            }
            if (r.Kind == ChangeKind.Action && r.Undone)
            {
                GUI.color = Color.gray;
                text += "  [undone]";
            }
            else if (r.Kind != ChangeKind.Action)
            {
                GUI.color = new Color(0.7f, 0.85f, 1f);
            }
            Widgets.Label(textRect, text.Truncate(textRect.width));
            GUI.color = Color.white;
            TooltipHandler.TipRegion(textRect, text);
            Text.Anchor = TextAnchor.UpperLeft;
        }

        static void DrawChange(Change c, int depth, Rect rect)
        {
            var line = new Rect(rect.x + 4f + depth * Indent + 34f, rect.y, rect.width - depth * Indent - 42f, rect.height);
            string text = $"{c.Label}:  {c.BeforeText}  ->  {c.AfterText}";
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(line, text.Truncate(line.width));
            Text.Anchor = TextAnchor.UpperLeft;
            TooltipHandler.TipRegion(line, text);
        }

        static void DrawUndoRedoButton(ChangeLog log, ChangeRecord r, List<ChangeRecord> children, Rect button)
        {
            if (!r.Undone)
            {
                int linked = log.Descendants(r).Count(d => !d.Undone);
                if (Widgets.ButtonText(button, "Undo"))
                    Run(log, r, null, undo: true, force: false);
                TooltipHandler.TipRegion(button, linked > 0
                    ? $"Undo this action and the {linked} grouped action{(linked == 1 ? "" : "s")} under it, as one step."
                    : "Undo this action.");
                return;
            }

            List<RedoMode> modes = log.RedoModes(r);
            if (Widgets.ButtonText(button, modes.Count > 1 ? "Redo..." : "Redo"))
            {
                if (modes.Count == 1)
                {
                    Run(log, r, modes[0], undo: false, force: false);
                }
                else
                {
                    var options = modes.Select(m => new FloatMenuOption(
                        $"{ModeLabel(log, r, m)} ({log.RedoSteps(r, m).Count} action{(log.RedoSteps(r, m).Count == 1 ? "" : "s")})",
                        () => Run(log, r, m, undo: false, force: false))).ToList();
                    Find.WindowStack.Add(new FloatMenu(options));
                }
            }
            if (modes.Count > 0)
                TooltipHandler.TipRegion(button, string.Join("\n", modes.Select(m => ModeLabel(log, r, m))));
        }

        static string ModeLabel(ChangeLog log, ChangeRecord r, RedoMode mode)
        {
            bool isParent = log.Children(r).Count > 0;
            switch (mode)
            {
                case RedoMode.Only: return isParent ? "Redo parent only" : "Redo this action only";
                case RedoMode.WithParent: return "Redo with parent";
                default: return "Redo parent and all grouped actions";
            }
        }

        static void Run(ChangeLog log, ChangeRecord r, RedoMode? mode, bool undo, bool force)
        {
            try
            {
                if (undo) log.Undo(r.Id, force, "log window", "Player");
                else log.Redo(r.Id, mode, force, "log window", "Player");
            }
            catch (ChangeConflictException e)
            {
                // The game changed since: ask before overwriting. Nothing was changed yet.
                string verb = undo ? "Undo" : "Redo";
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                    $"{e.Message.Split(new[] { " Nothing was changed." }, System.StringSplitOptions.None)[0]}\n\n" +
                    $"{verb} anyway and overwrite those values?",
                    () => Run(log, r, mode, undo, force: true),
                    destructive: true));
            }
            catch (Mcp.McpToolException e)
            {
                Messages.Message(e.Message, MessageTypeDefOf.RejectInput, historical: false);
            }
        }
    }
}
