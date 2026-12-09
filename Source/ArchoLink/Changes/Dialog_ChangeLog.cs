using System.Collections.Generic;
using System.Linq;
using ArchoLink.Mcp;
using RimWorld;
using UnityEngine;
using Verse;

namespace ArchoLink.Changes
{
    /// <summary>
    /// The change log window, opened from the ArchoLink mod settings. Newest entries first. An action with
    /// changes has a [+] button that expands it to list every change; Undo/Redo buttons act on it right here.
    /// </summary>
    public class Dialog_ChangeLog : Window
    {
        const float RowHeight = 30f;
        const float ChangeRowHeight = 24f;
        const float ButtonWidth = 80f;

        readonly HashSet<int> expanded = new HashSet<int>();
        Vector2 scroll;

        public override Vector2 InitialSize => new Vector2(950f, 700f);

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
                $"{log.Records.Count} entries, saved with this colony. Changes made by AI assistants through ArchoLink appear here.");
            GUI.color = Color.white;
            top += 30f;

            List<ChangeRecord> rows = log.Records.Reverse().ToList();
            float viewHeight = rows.Sum(RowTotalHeight);
            var outRect = new Rect(0f, top, inRect.width, inRect.height - top - CloseButSize.y - 10f);
            var viewRect = new Rect(0f, 0f, outRect.width - 16f, Mathf.Max(viewHeight, outRect.height));

            if (rows.Count == 0)
            {
                Widgets.Label(outRect, "Nothing yet.");
                return;
            }

            Widgets.BeginScrollView(outRect, ref scroll, viewRect);
            float y = 0f;
            for (int i = 0; i < rows.Count; i++)
            {
                ChangeRecord r = rows[i];
                float h = RowTotalHeight(r);
                // Only draw rows that are on screen; the log can hold up to a thousand entries.
                if (y + h >= scroll.y && y <= scroll.y + outRect.height)
                {
                    if (i % 2 == 1) Widgets.DrawLightHighlight(new Rect(0f, y, viewRect.width, h));
                    DrawRecord(log, r, new Rect(0f, y, viewRect.width, h));
                }
                y += h;
            }
            Widgets.EndScrollView();
        }

        float RowTotalHeight(ChangeRecord r) =>
            RowHeight + (expanded.Contains(r.Id) ? r.Changes.Count * ChangeRowHeight + 4f : 0f);

        void DrawRecord(ChangeLog log, ChangeRecord r, Rect rect)
        {
            var row = new Rect(rect.x, rect.y, rect.width, RowHeight);
            float x = row.x + 4f;

            // Expand/collapse toggle for actions that have changes.
            if (r.Kind == ChangeKind.Action && r.Changes.Count > 0)
            {
                bool open = expanded.Contains(r.Id);
                if (Widgets.ButtonText(new Rect(x, row.y + 3f, 28f, 24f), open ? "-" : "+"))
                {
                    if (open) expanded.Remove(r.Id); else expanded.Add(r.Id);
                }
                TooltipHandler.TipRegion(new Rect(x, row.y + 3f, 28f, 24f), open ? "Hide the changes" : "Show every change");
            }
            x += 34f;

            // Undo / Redo button for actions.
            float textRight = row.xMax;
            if (r.Kind == ChangeKind.Action)
            {
                var button = new Rect(row.xMax - ButtonWidth - 4f, row.y + 3f, ButtonWidth, 24f);
                if (Widgets.ButtonText(button, r.Undone ? "Redo" : "Undo"))
                    UndoOrRedo(log, r, force: false);
                textRight = button.x - 6f;
            }

            Text.Anchor = TextAnchor.MiddleLeft;
            var idRect = new Rect(x, row.y, 50f, RowHeight);
            Widgets.Label(idRect, $"#{r.Id}");
            x += 50f;

            var timeRect = new Rect(x, row.y, 230f, RowHeight);
            GUI.color = Color.gray;
            Widgets.Label(timeRect, r.GameTime ?? r.RealTime);
            GUI.color = Color.white;
            TooltipHandler.TipRegion(timeRect, $"{r.GameTime}\nYour clock: {r.RealTime}\nBy: {r.Source} ({r.Tool})");
            x += 235f;

            var textRect = new Rect(x, row.y, textRight - x, RowHeight);
            string text = r.Kind switch
            {
                ChangeKind.Action => $"{r.Summary}  ({r.Changes.Count} change{(r.Changes.Count == 1 ? "" : "s")})",
                _ => r.Summary,
            };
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

            // The changes, one per line.
            if (expanded.Contains(r.Id))
            {
                float y = row.yMax;
                foreach (Change c in r.Changes)
                {
                    var line = new Rect(rect.x + 120f, y, rect.width - 124f, ChangeRowHeight);
                    string lineText = $"{c.Label}:  {c.BeforeText}  ->  {c.AfterText}";
                    Widgets.Label(line, lineText.Truncate(line.width));
                    TooltipHandler.TipRegion(line, lineText);
                    y += ChangeRowHeight;
                }
            }
            Text.Anchor = TextAnchor.UpperLeft;
        }

        static void UndoOrRedo(ChangeLog log, ChangeRecord r, bool force)
        {
            bool redo = r.Undone;
            string verb = redo ? "redo" : "undo";

            // A conflict means the game changed since: ask before overwriting.
            if (!force)
            {
                string conflicts = ChangeLog.Conflicts(r, expectAfter: !redo);
                if (conflicts != null)
                {
                    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                        $"The game changed since #{r.Id}:\n\n{conflicts.Replace("; ", "\n")}\n\n" +
                        $"{verb.CapitalizeFirst()} anyway and overwrite those values?",
                        () => UndoOrRedo(log, r, force: true),
                        destructive: true));
                    return;
                }
            }

            try
            {
                if (redo) log.Redo(r.Id, force, "log window", "Player");
                else log.Undo(r.Id, force, "log window", "Player");
            }
            catch (McpToolException e)
            {
                Messages.Message(e.Message, MessageTypeDefOf.RejectInput, historical: false);
            }
        }
    }
}
