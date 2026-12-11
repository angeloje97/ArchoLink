using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace ArchoLink.Personas
{
    /// <summary>
    /// The signal collectors that feed persona scores and stage triggers (issue #44). Each signal is a
    /// name plus an amount; the persona Defs say how much each name is worth (signalWeights, and each
    /// stage's advanceSignals and redeemSignals). The full list of names is in the README's Personas
    /// section.
    ///
    /// Events, counted as they happen (checked every few seconds):
    ///   tale_&lt;TaleDef&gt;        a new tale in the tale log (tale_ExecutedPrisoner, tale_Recruited, tale_Marriage...)
    ///   history_&lt;EventDef&gt;    a recorded history event (history_HarvestedOrganFromGuest...)
    ///   colonist_died          a free colonist died
    ///   ai_use                 any ArchoLink tool call
    ///   request_micromanage    work-tab, schedule and policy tools
    ///   request_threats        threat and event questions
    ///   request_people         colonist, mood and relationship questions
    ///   request_advice         Almanac questions
    ///   ai_change, undo, redo  change log entries
    ///   feature_disabled       an ArchoLink feature was switched off in the mod settings
    /// Once a day:
    ///   tech_&lt;TechLevel&gt;      the colony's tech level (highest finished research)
    ///   meme_&lt;MemeDef&gt;        each meme of the colony's primary ideoligion
    ///   storyteller_&lt;Def&gt;     the storyteller
    ///   colony_day             one per day of colony age
    ///   features_off           how many ArchoLink features are switched off
    ///   persona_locked         the player has locked the persona
    ///   colony_near_collapse   two or fewer free colonists left
    /// </summary>
    public static class PersonaSignals
    {
        /// <summary>Signals raised off the main thread (tool calls) or inside game code (history events).</summary>
        static readonly ConcurrentQueue<string> pending = new ConcurrentQueue<string>();

        /// <summary>Free colonists seen alive at the last check, to notice deaths. Not saved; reseeded after a load.</summary>
        static HashSet<Pawn> livingColonists;
        static Game seededFor;

        static readonly Dictionary<string, string> ToolRequestKinds = new Dictionary<string, string>
        {
            ["set_work_priorities"] = "request_micromanage",
            ["get_work_priorities"] = "request_micromanage",
            ["create_policy"] = "request_micromanage",
            ["edit_policy"] = "request_micromanage",
            ["assign_policy"] = "request_micromanage",
            ["delete_policy"] = "request_micromanage",
            ["get_recent_events"] = "request_threats",
            ["get_colonist_info"] = "request_people",
            ["search_colonists"] = "request_people",
            ["list_colonists_by_item"] = "request_people",
            ["almanac_search"] = "request_advice",
            ["almanac_get"] = "request_advice",
        };

        /// <summary>Called by the MCP server for every tool call (any thread).</summary>
        public static void ToolCalled(string tool)
        {
            if (tool == null || tool == "archolink_boot" || pending.Count > 5000) return; // no colony ticking: don't grow forever
            pending.Enqueue("ai_use");
            if (ToolRequestKinds.TryGetValue(tool, out string kind)) pending.Enqueue(kind);
        }

        public static void Raise(string signal) { if (!string.IsNullOrEmpty(signal)) pending.Enqueue(signal); }

        /// <summary>Hooks history events (organ harvesting and others). Read-only: it only counts them.</summary>
        public static void Apply(Harmony harmony)
        {
            try
            {
                var record = AccessTools.Method(typeof(HistoryEventsManager), nameof(HistoryEventsManager.RecordEvent));
                if (record == null)
                {
                    Log.Warning("[ArchoLink] History events not found; personas won't count organ harvesting.");
                    return;
                }
                harmony.Patch(record, postfix: new HarmonyMethod(typeof(PersonaSignals), nameof(AfterRecordEvent)));
            }
            catch (Exception e)
            {
                Log.Warning($"[ArchoLink] Couldn't hook history events ({e.Message}); personas won't count organ harvesting.");
            }
        }

        static void AfterRecordEvent(HistoryEvent historyEvent)
        {
            try
            {
                if (historyEvent.def != null) pending.Enqueue("history_" + historyEvent.def.defName);
            }
            catch { /* counting must never break the game's own event */ }
        }

        /// <summary>Feeds everything since the last call into the colony's persona state.</summary>
        public static void Collect(PersonaState state, IList<PersonaProfile> profiles, int now)
        {
            PersonaCore core = state.Core;
            void Add(string signal, float amount = 1f) => core.AddSignal(profiles, signal, amount);

            while (pending.TryDequeue(out string s)) Add(s);

            // Tale log: tales have increasing ids.
            List<Tale> tales = Find.TaleManager?.AllTalesListForReading;
            if (tales != null)
            {
                int newest = state.lastTaleId;
                foreach (Tale t in tales)
                {
                    if (t?.def == null || t.id <= state.lastTaleId) continue;
                    if (state.lastTaleId >= 0) Add("tale_" + t.def.defName); // first run: take stock only
                    if (t.id > newest) newest = t.id;
                }
                state.lastTaleId = Math.Max(newest, 0);
            }

            // Change log: actions, undos and redos the AI (or the player) made.
            Changes.ChangeLog log = Changes.ChangeLog.ForCurrentGame;
            if (log != null)
            {
                int newest = state.lastChangeId;
                foreach (Changes.ChangeRecord r in log.Records)
                {
                    if (r.Id <= state.lastChangeId) continue;
                    if (state.lastChangeId >= 0)
                        Add(r.Kind switch
                        {
                            Changes.ChangeKind.Undo => "undo",
                            Changes.ChangeKind.Redo => "redo",
                            _ => "ai_change",
                        });
                    if (r.Id > newest) newest = r.Id;
                }
                state.lastChangeId = Math.Max(newest, 0);
            }

            CountDeaths(Add);

            int off = FeaturesOff();
            if (state.lastFeaturesOff >= 0 && off > state.lastFeaturesOff) Add("feature_disabled", off - state.lastFeaturesOff);
            state.lastFeaturesOff = off;

            if (state.lastDailyTick < 0 || now - state.lastDailyTick >= PersonaTuning.TicksPerDay)
            {
                if (state.lastDailyTick >= 0) Daily(state, Add, off);
                state.lastDailyTick = now;
            }
        }

        static void CountDeaths(Action<string, float> add)
        {
            List<Pawn> now = PawnsFinder.AllMaps_FreeColonists?.ToList() ?? new List<Pawn>();
            if (livingColonists == null || seededFor != Current.Game)
            {
                livingColonists = new HashSet<Pawn>(now);
                seededFor = Current.Game;
                return;
            }
            foreach (Pawn p in livingColonists)
                if (p != null && p.Dead) add("colonist_died", 1f);
            livingColonists = new HashSet<Pawn>(now);
        }

        static void Daily(PersonaState state, Action<string, float> add, int featuresOff)
        {
            add("colony_day", 1f);
            add("tech_" + ColonyTechLevel(), 1f);
            if (ModsConfig.IdeologyActive)
            {
                var memes = Faction.OfPlayer?.ideos?.PrimaryIdeo?.memes;
                if (memes != null)
                    foreach (MemeDef m in memes)
                        if (m != null) add("meme_" + m.defName, 1f);
            }
            if (Find.Storyteller?.def != null) add("storyteller_" + Find.Storyteller.def.defName, 1f);
            if (featuresOff > 0) add("features_off", featuresOff);
            if (state.Core.LockedTo != null) add("persona_locked", 1f);
            int colonists = PawnsFinder.AllMaps_FreeColonists?.Count() ?? 0;
            if (colonists > 0 && colonists <= 2) add("colony_near_collapse", 1f);
        }

        /// <summary>The highest tech level among finished research projects (the faction's own level if none).</summary>
        public static TechLevel ColonyTechLevel()
        {
            TechLevel level = Faction.OfPlayer?.def?.techLevel ?? TechLevel.Neolithic;
            foreach (ResearchProjectDef r in DefDatabase<ResearchProjectDef>.AllDefsListForReading)
                if (r.IsFinished && r.techLevel > level) level = r.techLevel;
            return level;
        }

        /// <summary>ArchoLink features the player has switched off (Archotech Vision is off by default, so it doesn't count).</summary>
        public static int FeaturesOff()
        {
            ArchoLinkSettings s = ArchoLinkMod.Settings;
            if (s == null) return 0;
            int off = 0;
            if (!s.notifyFromTools) off++;
            if (!s.notifyFromAI) off++;
            if (!s.eventFeed) off++;
            return off;
        }
    }
}
