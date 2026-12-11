using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using ArchoLink.Tools;
using RimWorld;
using Verse;

namespace ArchoLink.Colonists
{
    /// <summary>When and how one colonist joined.</summary>
    public class JoinRecord : IExposable
    {
        public string PawnId;
        public string PawnName;
        /// <summary>Ticks since the colony started (Find.TickManager.TicksGame) when they joined.</summary>
        public int Tick;
        public string Date;
        /// <summary>A short label such as "starting colonist", "wanderer joined", "recruited prisoner" or "unknown".</summary>
        public string Method;
        /// <summary>The letter or quest it came from, when known, e.g. "Wanderer joins: Maria".</summary>
        public string Source;
        /// <summary>True when worked out after the fact (the colonist joined before ArchoLink was tracking).</summary>
        public bool Estimated;

        public void ExposeData()
        {
            Scribe_Values.Look(ref PawnId, "pawnId");
            Scribe_Values.Look(ref PawnName, "pawnName");
            Scribe_Values.Look(ref Tick, "tick");
            Scribe_Values.Look(ref Date, "date");
            Scribe_Values.Look(ref Method, "method");
            Scribe_Values.Look(ref Source, "source");
            Scribe_Values.Look(ref Estimated, "estimated");
        }

        public JsonObject ToJson() => new JsonObject
        {
            ["date"] = Date,
            ["method"] = Method,
            ["source"] = Source,
            ["estimated"] = Estimated,
        };
    }

    /// <summary>
    /// Remembers when and how each colonist joined the colony (issue #11). Saved with the game inside
    /// ArchoLinkGameComponent, so removing ArchoLink leaves saves loadable.
    ///
    /// How it notices a join: every few seconds of game time it compares the colonists with the ones it
    /// already knows. That needs no patching of the game's code. To tell how someone joined it looks at
    /// what the game itself recorded: letters in the archive that mention them around that time ("Wanderer
    /// joins", "Refugee", rescue quests...), quests that involve them, their age (born here), and their
    /// records (time spent as a prisoner means they were recruited).
    ///
    /// Colonists who were already there when ArchoLink first saw the save are backfilled: the join date is
    /// today minus their "time as colonist" record, and the result is marked estimated.
    /// </summary>
    public class JoinTracker : IExposable
    {
        const int CheckInterval = 250; // ticks, about 4 seconds at normal speed
        const int StartWindow = GenDate.TicksPerHour * 6;

        Dictionary<string, JoinRecord> joins = new Dictionary<string, JoinRecord>();
        bool initialized;

        public JoinRecord For(Pawn pawn) => pawn != null && joins.TryGetValue(pawn.ThingID, out var r) ? r : null;

        /// <summary>Called every tick by the game component; does real work every CheckInterval ticks.</summary>
        public void Tick()
        {
            int now = Find.TickManager.TicksGame;
            if (now % CheckInterval != 0) return;
            try { Check(); }
            catch (Exception e) { Log.ErrorOnce($"[ArchoLink] Join tracking failed: {e}", 0x41C4); }
        }

        public void Check()
        {
            int now = Find.TickManager.TicksGame;
            // The first check in a save: a brand-new colony's colonists are its starting colonists; in an
            // older save everyone already present gets an estimated record.
            bool backfill = !initialized && now > StartWindow;
            foreach (Pawn pawn in PawnsFinder.AllMaps_FreeColonists)
            {
                if (joins.ContainsKey(pawn.ThingID)) continue;
                JoinRecord record = Detect(pawn, estimated: !initialized && backfill);
                joins[pawn.ThingID] = record;
                // A live join is a relationship worth remembering (#48); the first-load stock-take isn't.
                if (initialized) Identity.IdentityRuntime.RecordJoin(record);
            }
            initialized = true;
        }

        static JoinRecord Detect(Pawn pawn, bool estimated)
        {
            int now = Find.TickManager.TicksGame;
            int timeAsColonist = (int)(pawn.records?.GetValue(RecordDefOf.TimeAsColonistOrColonyAnimal) ?? 0f);
            // Live detection happens within a few seconds of the join; for a backfill, use the record.
            int tick = estimated ? Math.Max(0, now - timeAsColonist) : now;

            var record = new JoinRecord
            {
                PawnId = pawn.ThingID,
                PawnName = ColonyTools.FullName(pawn),
                Tick = tick,
                Date = GameDates.At(GameDates.GameToAbs(tick)),
                Estimated = estimated,
            };
            (record.Method, record.Source) = Method(pawn, tick, estimated);
            return record;
        }

        static (string method, string source) Method(Pawn pawn, int tick, bool estimated)
        {
            if (tick <= StartWindow)
                return ("starting colonist", null);

            // Born here: their age is about as long as they've been a colonist.
            long age = pawn.ageTracker?.AgeBiologicalTicks ?? long.MaxValue;
            int timeAsColonist = (int)(pawn.records?.GetValue(RecordDefOf.TimeAsColonistOrColonyAnimal) ?? 0f);
            if (age <= Math.Max(timeAsColonist, Find.TickManager.TicksGame - tick) + GenDate.TicksPerDay)
                return ("born in colony", null);

            // A letter about them near the join time is the best source of how.
            int window = estimated ? GenDate.TicksPerDay * 3 : GenDate.TicksPerDay * 2;
            IArchivable letter = Find.Archive?.ArchivablesListForReading
                .Where(a => Math.Abs(a.CreatedTicksGame - tick) <= window && Mentions(a.LookTargets, pawn))
                .OrderBy(a => Math.Abs(a.CreatedTicksGame - tick))
                .FirstOrDefault();
            if (letter != null)
            {
                string label = PlainText.Plain(letter.ArchivedLabel);
                return (MethodFromText(label) ?? "letter", label);
            }

            // A quest that involves them (e.g. a quest reward or a joiner quest).
            Quest quest = Find.QuestManager?.QuestsListForReading
                .Where(q => q.QuestLookTargets.Any(t => t.Thing == pawn))
                .OrderBy(q => Math.Abs(q.appearanceTick - tick))
                .FirstOrDefault();
            if (quest != null)
                return ("quest", PlainText.Plain(quest.name));

            if (pawn.IsSlave)
                return ("enslaved", null);
            if ((pawn.records?.GetValue(RecordDefOf.TimeAsPrisoner) ?? 0f) > 0f)
                return ("recruited prisoner", null);

            return ("unknown", null);
        }

        static bool Mentions(LookTargets targets, Pawn pawn) =>
            targets != null && targets.targets != null && targets.targets.Any(t => t.Thing == pawn);

        /// <summary>Best-effort reading of a letter title (English game text) into a join method.</summary>
        static string MethodFromText(string label)
        {
            string l = label?.ToLowerInvariant() ?? "";
            if (l.Contains("wanderer")) return "wanderer joined";
            if (l.Contains("refugee") || l.Contains("chased")) return "refugee";
            if (l.Contains("rescue") || l.Contains("escape pod") || l.Contains("transport pod")) return "rescued";
            if (l.Contains("recruit")) return "recruited prisoner";
            if (l.Contains("birth") || l.Contains("born")) return "born in colony";
            if (l.Contains("beggar") || l.Contains("trader") || l.Contains("bought")) return "bought or traded";
            if (l.Contains("slave")) return "slave";
            if (l.Contains("quest") || l.Contains("reward")) return "quest";
            if (l.Contains("join")) return "joined";
            return null;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref initialized, "initialized");
            Scribe_Collections.Look(ref joins, "joins", LookMode.Value, LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                joins ??= new Dictionary<string, JoinRecord>();
                foreach (string key in joins.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList())
                    joins.Remove(key);
            }
        }
    }
}
