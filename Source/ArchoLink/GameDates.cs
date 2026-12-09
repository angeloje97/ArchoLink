using RimWorld;
using UnityEngine;
using Verse;

namespace ArchoLink
{
    /// <summary>Turns game ticks into the colony's calendar text, e.g. "5th of Jugust, 5501, 14h".</summary>
    public static class GameDates
    {
        /// <summary>The date and hour at an absolute tick (Find.TickManager.TicksAbs scale). Null if it can't be worked out.</summary>
        public static string At(long absTicks)
        {
            try
            {
                // The calendar depends on where on the planet you are (seasons and time zones).
                Map map = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
                Vector2 longLat = map != null ? Find.WorldGrid.LongLatOf(map.Tile) : Vector2.zero;
                return GenDate.DateFullStringWithHourAt(absTicks, longLat);
            }
            catch
            {
                return null;
            }
        }

        public static string Now() => At(Find.TickManager.TicksAbs);

        /// <summary>Converts a TicksGame value (ticks since this colony started) to the absolute tick scale.</summary>
        public static long GameToAbs(int ticksGame) => ticksGame + (long)(Find.TickManager.TicksAbs - Find.TickManager.TicksGame);
    }
}
