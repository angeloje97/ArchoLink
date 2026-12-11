using System;
using System.Collections.Generic;
using System.Linq;
using ArchoLink.Tools;
using RimWorld;
using Verse;

namespace ArchoLink.Events
{
    /// <summary>
    /// Finds major game events for the event feed (issue #32), on the main thread, without patching the game.
    /// About once a second of game time it compares what it sees now with what it saw last time:
    /// - threats: new raid and other threat letters (big and small) in the letter archive, so a letter the
    ///   player dismissed at once still counts;
    /// - game conditions (solar flare, toxic fallout, eclipse...) that started or ended, on every map and the world;
    /// - free colonists who went down or died.
    /// It only reads game state. On the first check after a game loads it just takes stock, so loading a save
    /// doesn't report old events. Failures are logged once and skipped; they never reach the game loop.
    /// </summary>
    public sealed class EventDetector
    {
        const int CheckInterval = 60; // ticks: about one second at normal speed

        bool initialized;
        int lastLetterTick;
        readonly HashSet<IArchivable> seenLetters = new HashSet<IArchivable>();
        readonly Dictionary<string, (GameCondition condition, string map)> conditions = new Dictionary<string, (GameCondition, string)>();
        readonly Dictionary<string, Pawn> colonists = new Dictionary<string, Pawn>();
        readonly HashSet<string> downed = new HashSet<string>();

        /// <summary>Called every tick by the game component; does real work every CheckInterval ticks.</summary>
        public void Tick()
        {
            if (!EventFeed.DetectorNeeded) { initialized = false; return; }
            if (Find.TickManager.TicksGame % CheckInterval != 0) return;
            try { Check(); }
            catch (Exception e) { Log.ErrorOnce($"[ArchoLink] Event detection failed: {e}", 0x5E7D); }
        }

        void Check()
        {
            bool report = initialized;
            CheckLetters(report);
            CheckConditions(report);
            CheckColonists(report);
            initialized = true;
        }

        // ---------------------------------------------------------------- threats

        void CheckLetters(bool report)
        {
            int newest = lastLetterTick;
            foreach (IArchivable item in Find.Archive.ArchivablesListForReading)
            {
                if (!(item is Letter letter)) continue;
                int created = item.CreatedTicksGame;
                if (created < lastLetterTick || seenLetters.Contains(item)) continue;
                seenLetters.Add(item);
                newest = Math.Max(newest, created);
                if (!report) continue;
                if (letter.def != LetterDefOf.ThreatBig && letter.def != LetterDefOf.ThreatSmall) continue;

                var e = new GameEvent
                {
                    Type = "threat",
                    Severity = letter.def == LetterDefOf.ThreatBig ? "major" : "minor",
                    Summary = PlainText.Plain(item.ArchivedLabel),
                    Detail = PlainText.Plain(item.ArchivedTooltip),
                    GameDate = GameDates.Now(),
                    TimeUtc = DateTime.UtcNow,
                    Map = MapName(letter.lookTargets?.PrimaryTarget.Map),
                };
                EventFeed.Publish(e);
            }
            // Keep the "seen" set small: only letters from the newest tick can be seen twice.
            if (newest > lastLetterTick)
            {
                lastLetterTick = newest;
                seenLetters.RemoveWhere(l => l.CreatedTicksGame < lastLetterTick);
            }
        }

        // ---------------------------------------------------------------- game conditions

        void CheckConditions(bool report)
        {
            var now = new Dictionary<string, (GameCondition, string)>();
            Collect(now, Find.World?.gameConditionManager, "world");
            foreach (Map map in Find.Maps)
                Collect(now, map.gameConditionManager, MapName(map));

            if (report)
            {
                foreach (var pair in now)
                    if (!conditions.ContainsKey(pair.Key)) PublishCondition("condition_started", pair.Value.Item1, pair.Value.Item2);
                foreach (var pair in conditions)
                    if (!now.ContainsKey(pair.Key)) PublishCondition("condition_ended", pair.Value.condition, pair.Value.map);
            }
            conditions.Clear();
            foreach (var pair in now) conditions[pair.Key] = pair.Value;
        }

        static void Collect(Dictionary<string, (GameCondition, string)> into, GameConditionManager manager, string where)
        {
            if (manager == null) return;
            foreach (GameCondition condition in manager.ActiveConditions)
                into[$"{where}|{condition.def.defName}|{condition.startTick}"] = (condition, where);
        }

        static void PublishCondition(string type, GameCondition condition, string where)
        {
            LetterDef letter = condition.def.letterDef;
            bool major = letter == LetterDefOf.ThreatBig || letter == LetterDefOf.NegativeEvent || letter == LetterDefOf.ThreatSmall;
            string label = PlainText.Plain(condition.LabelCap);
            EventFeed.Publish(new GameEvent
            {
                Type = type,
                Severity = major ? "major" : "minor",
                Summary = type == "condition_started" ? $"{label} started" : $"{label} ended",
                Detail = condition.def.defName,
                GameDate = GameDates.Now(),
                TimeUtc = DateTime.UtcNow,
                Map = where == "world" ? "whole world" : where,
            });
        }

        // ---------------------------------------------------------------- colonists

        void CheckColonists(bool report)
        {
            var present = new HashSet<string>();
            foreach (Pawn pawn in ColonyTools.Colonists())
            {
                present.Add(pawn.ThingID);
                colonists[pawn.ThingID] = pawn;
            }

            foreach (var pair in colonists.ToList())
            {
                Pawn pawn = pair.Value;
                if (pawn.Dead)
                {
                    if (report) PublishPawn("colonist_killed", pawn, $"{Name(pawn)} has died");
                    colonists.Remove(pair.Key);
                    downed.Remove(pair.Key);
                    continue;
                }
                if (!present.Contains(pair.Key))
                {
                    // Left the map (caravan, kidnapped, left the colony): stop watching until they're back.
                    colonists.Remove(pair.Key);
                    downed.Remove(pair.Key);
                    continue;
                }
                if (pawn.Downed)
                {
                    if (downed.Add(pair.Key) && report) PublishPawn("colonist_downed", pawn, $"{Name(pawn)} is down");
                }
                else
                {
                    downed.Remove(pair.Key);
                }
            }
        }

        static void PublishPawn(string type, Pawn pawn, string summary)
        {
            var e = new GameEvent
            {
                Type = type,
                Severity = "major",
                Summary = summary,
                GameDate = GameDates.Now(),
                TimeUtc = DateTime.UtcNow,
                Map = MapName(pawn.MapHeld),
            };
            e.Pawns.Add((pawn.ThingID, Name(pawn)));
            EventFeed.Publish(e);
        }

        static string Name(Pawn pawn) => PlainText.Plain(pawn.LabelShortCap);

        static string MapName(Map map) => map == null ? null : PlainText.Plain(map.Parent?.LabelCap ?? map.ToString());
    }
}
