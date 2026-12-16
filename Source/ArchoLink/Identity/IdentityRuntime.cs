using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using RimWorld;
using Verse;

namespace ArchoLink.Identity
{
    /// <summary>
    /// The AI's in-game identity for the loaded save (issue #48):
    /// - consent: the first-use warning, asked once per save; until the player continues, ArchoLink sends
    ///   no persona or behavior-changing instructions (archolink_boot answers in a neutral voice);
    /// - the System Startup Phase: after every load, tool results tell the assistant to call
    ///   archolink_boot first, and boot tells it where its memories are and how to use them;
    /// - save-scoped memory: meaningful events, relationships, preferences and goals, a few retrieved at a
    ///   time, with player controls (Dialog_AiMemories).
    /// Game data is touched on the main thread only; the cached flags and <see cref="Header"/> are safe from
    /// the server's threads.
    /// </summary>
    public static class IdentityRuntime
    {
        /// <summary>Most memories a save keeps. Past it, the least important oldest "game" memory goes first.</summary>
        public const int MaxMemories = 300;
        public const int DefaultRecall = 5;
        public const int MaxRecall = 10;
        public const int MaxTextLength = 300;

        static volatile int consentCache = (int)IdentityConsent.Unanswered;
        static volatile bool memoryOffCache;
        // Startup phase: every load gets a new number; archolink_boot marks it done for that number.
        static volatile int loadNumber;
        static volatile int bootedLoad = -1;

        static IdentityState StateOrNull => ArchoLinkGameComponent.Instance?.Identity;

        /// <summary>Goes up by one every time a colony is loaded or started: one game session (#49). Any thread.</summary>
        public static int LoadNumber => loadNumber;

        /// <summary>The player allowed the AI identity for this save. Any thread.</summary>
        public static bool Allowed => Current.ProgramState == ProgramState.Playing && consentCache == (int)IdentityConsent.Allowed;

        public static IdentityConsent Consent => (IdentityConsent)consentCache;

        /// <summary>Memories are recorded and retrieved: consent given and memory not switched off. Any thread.</summary>
        public static bool MemoryActive => Allowed && !memoryOffCache;

        // ---- Load and consent (Section 1) ----

        /// <summary>After a load or a new game: cache the answer, start a new startup phase, and ask if needed.</summary>
        public static void Init(IdentityState state)
        {
            if (state == null) return;
            Cache(state);
            loadNumber++;
            if (state.consent == IdentityConsent.Unanswered)
                LongEventHandler.ExecuteWhenFinished(() =>
                {
                    if (StateOrNull?.consent == IdentityConsent.Unanswered && !Find.WindowStack.IsOpen<Dialog_IdentityConsent>())
                        Find.WindowStack.Add(new Dialog_IdentityConsent(firstUse: true));
                });
        }

        static void Cache(IdentityState state)
        {
            consentCache = (int)(state?.consent ?? IdentityConsent.Unanswered);
            memoryOffCache = state?.memoryOff ?? false;
        }

        /// <summary>The player's answer in the warning window (or a change from the mod settings). Main thread.</summary>
        public static void SetConsent(IdentityConsent answer)
        {
            IdentityState state = StateOrNull;
            if (state == null) return;
            state.consent = answer;
            state.consentTick = Find.TickManager?.TicksGame ?? 0;
            Cache(state);
            Personas.PersonaRuntime.RefreshHeader(ArchoLinkGameComponent.Instance?.Personas);
            bootedLoad = -1; // the assistant should re-run the startup phase to pick up the change
            Log.Message($"[ArchoLink] AI identity for this save: {answer}");
        }

        // ---- System Startup Phase (Section 2) ----

        /// <summary>
        /// The first line of every tool result until archolink_boot has run since the colony loaded, or
        /// null. Any thread.
        /// </summary>
        public static string Header =>
            Current.ProgramState == ProgramState.Playing && bootedLoad != loadNumber
                ? "ArchoLink System Startup Phase pending: a colony was loaded. Call archolink_boot now, before " +
                  "anything else, to get your instructions for this game and where your memories are."
                : null;

        /// <summary>archolink_boot ran for the current load. Main thread.</summary>
        public static void MarkBooted() => bootedLoad = loadNumber;

        /// <summary>The startup-phase block archolink_boot returns once the player has allowed the AI identity.</summary>
        public static JsonObject StartupPhase()
        {
            IdentityState state = StateOrNull;
            var phase = new JsonObject
            {
                ["phase"] = "System Startup Phase",
                ["instructions"] =
                    "This is the start of a new game session. Follow this briefing before ordinary interactions. " +
                    "You have an in-game identity in this colony that may develop preferences and remember events. " +
                    "Your ArchoLink memories belong to this RimWorld save only; your own app may keep separate memory, " +
                    "which ArchoLink can't see or erase, so don't treat it as this colony's history.",
            };
            if (state == null || state.memoryOff)
            {
                phase["memory"] = new JsonObject
                {
                    ["status"] = "off",
                    ["how_to_use"] = "The player switched ArchoLink memory off for this save. Don't record or look up memories; " +
                                     "archolink_remember and archolink_recall will say so.",
                };
                return phase;
            }
            phase["memory"] = new JsonObject
            {
                ["status"] = "on",
                ["where"] = "Saved inside this RimWorld save by ArchoLink. Other saves have their own memories.",
                ["count"] = state.memories.Count,
                ["how_to_retrieve"] = "archolink_recall with a few keywords (a colonist's name, \"raid\", \"goal\") returns " +
                                      $"the {DefaultRecall} most relevant memories (at most {MaxRecall}). Recall only what the " +
                                      "current question needs, not everything.",
                ["how_to_record"] = "ArchoLink records major events and new colonists by itself. Use archolink_remember only for " +
                                    "meaningful things the player tells you or decides: relationships, preferences and goals. " +
                                    "Never record routine actions.",
                ["how_to_use"] = "Let memories shape your tone and suggestions. Colony facts still come from the tools: a " +
                                 "memory is what happened then, not what is true now. The player can view, forget or " +
                                 "clear memories in ArchoLink's mod settings.",
                ["recent_important"] = new JsonArray(Pick(state, null, null, 3).Select(m => (JsonNode)ToJson(m)).ToArray()),
            };
            return phase;
        }

        // ---- Memory (Section 3) ----

        /// <summary>Records a memory if memory is active. Main thread. Returns it, or null when not recorded.</summary>
        public static AiMemory Record(string kind, string text, int importance, IEnumerable<string> pawnIds = null, string source = "game")
        {
            IdentityState state = StateOrNull;
            if (state == null || !MemoryActive || string.IsNullOrWhiteSpace(text)) return null;
            text = text.Trim();
            if (text.Length > MaxTextLength) text = text.Substring(0, MaxTextLength);
            int now = Find.TickManager.TicksGame;
            // The same text recorded again within a day (e.g. a re-sent letter) is one memory.
            if (state.memories.Any(m => m.text == text && now - m.tick < GenDate.TicksPerDay)) return null;
            var memory = new AiMemory
            {
                id = state.nextMemoryId++,
                tick = now,
                date = GameDates.Now(),
                kind = AiMemory.Kinds.Contains(kind) ? kind : AiMemory.Event,
                text = text,
                source = source,
                importance = Math.Max(1, Math.Min(3, importance)),
                pawnIds = pawnIds?.Where(p => !string.IsNullOrEmpty(p)).Distinct().ToList() ?? new List<string>(),
            };
            state.memories.Add(memory);
            Prune(state);
            return memory;
        }

        static void Prune(IdentityState state)
        {
            while (state.memories.Count > MaxMemories)
            {
                // Things the AI was told to remember outlast automatic event memories.
                AiMemory drop = state.memories
                    .OrderBy(m => m.source == "ai" ? 1 : 0)
                    .ThenBy(m => m.importance)
                    .ThenBy(m => m.tick)
                    .First();
                state.memories.Remove(drop);
            }
        }

        /// <summary>A major-event feed event worth remembering (raids, deaths, big conditions). Main thread.</summary>
        public static void RecordEvent(Events.GameEvent e)
        {
            if (e == null || !MemoryActive) return;
            int importance;
            switch (e.Type)
            {
                case "threat": importance = e.Severity == "major" ? 3 : 0; break;
                case "colonist_killed": importance = 3; break;
                case "condition_started": importance = e.Severity == "major" ? 2 : 0; break;
                default: importance = 0; break; // downed colonists, conditions ending: too routine
            }
            if (importance == 0) return;
            Record(AiMemory.Event, e.Summary, importance, e.Pawns.Select(p => p.id));
        }

        /// <summary>Someone joined the colony (a live join, not the first-load backfill). Main thread.</summary>
        public static void RecordJoin(Colonists.JoinRecord join)
        {
            if (join == null || join.Estimated || !MemoryActive) return;
            string how = join.Method == null || join.Method == "unknown" ? "" : $" ({join.Method})";
            Record(AiMemory.Relationship, $"{join.PawnName} joined the colony{how}.", 2, new[] { join.PawnId });
        }

        /// <summary>The persona switched or changed stage. Main thread.</summary>
        public static void RecordPersona(string text) => Record(AiMemory.Event, text, 2);

        /// <summary>
        /// The memories that best fit a query: keyword matches first, then importance and recency. With no
        /// query, the most important recent ones. Main thread.
        /// </summary>
        public static List<AiMemory> Pick(IdentityState state, string query, string kind, int limit)
        {
            if (state == null) return new List<AiMemory>();
            string[] words = Words(query);
            int now = Find.TickManager?.TicksGame ?? 0;
            return state.memories
                .Where(m => kind == null || m.kind == kind)
                .Select(m => (m, score: Score(m, words, now)))
                .Where(x => words.Length == 0 || x.score >= 10f)
                .OrderByDescending(x => x.score)
                .ThenByDescending(x => x.m.tick)
                .Take(Math.Max(1, Math.Min(MaxRecall, limit)))
                .Select(x => x.m)
                .ToList();
        }

        static float Score(AiMemory m, string[] words, int now)
        {
            string text = (m.text + " " + m.kind).ToLowerInvariant();
            int hits = words.Count(w => text.Contains(w));
            float days = Math.Max(0, now - m.tick) / (float)GenDate.TicksPerDay;
            float recency = 1f / (1f + days / 15f); // halves after about 15 in-game days
            return hits * 10f + m.importance + recency * 2f;
        }

        static string[] Words(string query) =>
            (query ?? "").ToLowerInvariant()
                .Split(new[] { ' ', ',', '.', ';', ':', '!', '?', '"', '\'', '(', ')', '/', '-' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Length >= 3)
                .Distinct()
                .ToArray();

        public static JsonObject ToJson(AiMemory m) => new JsonObject
        {
            ["id"] = m.id,
            ["date"] = m.date,
            ["kind"] = m.kind,
            ["text"] = m.text,
            ["source"] = m.source,
            ["importance"] = m.importance,
        };

        // ---- Player controls (Section 4) ----

        public static IdentityState State => StateOrNull;

        public static void Forget(AiMemory memory)
        {
            StateOrNull?.memories.Remove(memory);
        }

        public static void ClearAll()
        {
            IdentityState state = StateOrNull;
            if (state == null) return;
            state.memories.Clear();
            Log.Message("[ArchoLink] Cleared all AI memories for this save.");
        }

        public static void SetMemoryOff(bool off)
        {
            IdentityState state = StateOrNull;
            if (state == null) return;
            state.memoryOff = off;
            Cache(state);
        }
    }
}
