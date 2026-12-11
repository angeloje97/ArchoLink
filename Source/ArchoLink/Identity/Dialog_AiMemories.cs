using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace ArchoLink.Identity
{
    /// <summary>
    /// The player's view of the AI's memories for the loaded save (issue #48 Section 4), opened from
    /// ArchoLink's mod settings: newest first, each with a Forget button, a switch to stop recording, and
    /// Clear all. A forgotten memory is deleted, so archolink_recall can no longer return it.
    /// </summary>
    public class Dialog_AiMemories : Window
    {
        const float RowHeight = 54f;
        const float ButtonWidth = 90f;

        Vector2 scroll;

        public override Vector2 InitialSize => new Vector2(900f, 640f);

        public Dialog_AiMemories()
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
            Widgets.Label(new Rect(0f, 0f, inRect.width, 35f), "AI memories for this colony");
            Text.Font = GameFont.Small;

            IdentityState state = IdentityRuntime.State;
            float top = 40f;
            if (state == null)
            {
                Widgets.Label(new Rect(0f, top, inRect.width, 30f), "Load a colony to see its memories. Each save has its own.");
                return;
            }
            if (state.consent != IdentityConsent.Allowed)
            {
                GUI.color = ColorLibrary.Gold;
                Widgets.Label(new Rect(0f, top, inRect.width, 24f),
                    "The AI identity isn't allowed for this colony, so nothing is recorded. Change it in the mod settings.");
                GUI.color = Color.white;
                top += 28f;
            }

            // Recording switch and Clear all.
            bool record = !state.memoryOff;
            bool before = record;
            Widgets.CheckboxLabeled(new Rect(0f, top, 340f, 28f), "Record and use memories in this colony", ref record);
            TooltipHandler.TipRegion(new Rect(0f, top, 340f, 28f),
                "Off: ArchoLink records nothing new and your assistant can't look memories up. Existing memories are kept until you forget them.");
            if (record != before) IdentityRuntime.SetMemoryOff(!record);
            var clearRect = new Rect(inRect.width - 160f, top, 160f, 28f);
            if (state.memories.Count > 0 && Widgets.ButtonText(clearRect, "Clear all memories"))
            {
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                    $"Clear all {state.memories.Count} AI memories for this colony?\n\nYour assistant won't be able to recall " +
                    "any of them. This can't be undone. (Memories your AI app keeps itself aren't affected.)",
                    () =>
                    {
                        IdentityRuntime.ClearAll();
                        Messages.Message("All ArchoLink AI memories for this colony were cleared.", MessageTypeDefOf.NeutralEvent, historical: false);
                    },
                    destructive: true));
            }
            top += 34f;

            GUI.color = Color.gray;
            Widgets.Label(new Rect(0f, top, inRect.width, 24f),
                $"{state.memories.Count} memories, saved with this colony. \"game\" ones ArchoLink recorded from events; \"ai\" ones your assistant chose to remember.");
            GUI.color = Color.white;
            top += 28f;

            List<AiMemory> list = state.memories.OrderByDescending(m => m.tick).ThenByDescending(m => m.id).ToList();
            var outRect = new Rect(0f, top, inRect.width, inRect.height - top - CloseButSize.y - 10f);
            if (list.Count == 0)
            {
                Widgets.Label(outRect, "No memories yet. Major events, new colonists and things your assistant is asked to remember appear here.");
                return;
            }
            var viewRect = new Rect(0f, 0f, outRect.width - 16f, list.Count * RowHeight);
            Widgets.BeginScrollView(outRect, ref scroll, viewRect);
            AiMemory forget = null;
            for (int i = 0; i < list.Count; i++)
            {
                AiMemory m = list[i];
                var row = new Rect(0f, i * RowHeight, viewRect.width, RowHeight - 4f);
                if (i % 2 == 1) Widgets.DrawLightHighlight(row);
                var textRect = new Rect(row.x + 6f, row.y + 2f, row.width - ButtonWidth - 18f, row.height - 4f);
                GUI.color = Color.gray;
                Text.Font = GameFont.Tiny;
                Widgets.Label(new Rect(textRect.x, textRect.y, textRect.width, 18f),
                    $"{m.date} · {m.kind} · {m.source} · importance {m.importance}");
                Text.Font = GameFont.Small;
                GUI.color = Color.white;
                Widgets.Label(new Rect(textRect.x, textRect.y + 18f, textRect.width, textRect.height - 18f), m.text);
                if (Widgets.ButtonText(new Rect(row.xMax - ButtonWidth - 6f, row.y + (row.height - 30f) / 2f, ButtonWidth, 30f), "Forget"))
                    forget = m;
            }
            Widgets.EndScrollView();
            if (forget != null) IdentityRuntime.Forget(forget);
        }
    }
}
