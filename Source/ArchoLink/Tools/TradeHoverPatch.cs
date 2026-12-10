using System;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace ArchoLink.Tools
{
    /// <summary>
    /// Records which trade row the mouse is over (ArchoLink#33), for get_player_context. While the trade
    /// list draws, each row checks the mouse; the result is kept once per repaint, so moving off every row
    /// clears it. Read-only: nothing here changes how the dialog draws or behaves.
    /// </summary>
    public static class TradeHoverPatch
    {
        static Tradeable candidate;

        public static void Apply(Harmony harmony)
        {
            try
            {
                var fill = AccessTools.Method(typeof(Dialog_Trade), "FillMainRect");
                var row = AccessTools.Method(typeof(TradeUI), nameof(TradeUI.DrawTradeableRow));
                if (fill == null || row == null)
                {
                    Log.Warning("[ArchoLink] Trade dialog methods not found; get_player_context will use the rows set to buy or sell instead of the hovered row.");
                    return;
                }
                harmony.Patch(fill, prefix: new HarmonyMethod(typeof(TradeHoverPatch), nameof(BeforeList)),
                                    postfix: new HarmonyMethod(typeof(TradeHoverPatch), nameof(AfterList)));
                harmony.Patch(row, postfix: new HarmonyMethod(typeof(TradeHoverPatch), nameof(AfterRow)));
            }
            catch (Exception e)
            {
                Log.Warning($"[ArchoLink] Couldn't hook the trade dialog ({e.Message}); get_player_context will use the rows set to buy or sell.");
            }
        }

        static void BeforeList() => candidate = null;

        static void AfterRow(Rect rect, Tradeable trad)
        {
            if (trad != null && Mouse.IsOver(rect)) candidate = trad;
        }

        static void AfterList()
        {
            if (Event.current != null && Event.current.type == EventType.Repaint)
                PlayerContextTool.HoveredTradeable = candidate;
        }
    }
}
