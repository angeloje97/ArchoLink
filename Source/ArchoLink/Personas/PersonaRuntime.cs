using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using LudeonTK;
using RimWorld;
using Verse;

namespace ArchoLink.Personas
{
    /// <summary>
    /// Runs the persona system for the loaded colony: collects signals and applies switches and stage
    /// changes (issues #43, #44), keeps the one-line header for tool results (#45), and sends the
    /// stage-change letters (#46). Main thread only, except <see cref="Header"/>.
    /// </summary>
    public static class PersonaRuntime
    {
        const int CheckInterval = 250; // about four seconds at normal speed

        /// <summary>
        /// The data rule every persona follows (issue #41). Part of every briefing.
        /// </summary>
        public const string DataRule =
            "Data never bends to the persona: colony facts, numbers and tool results are always reported exactly as the " +
            "tools give them. The persona changes tone, never truth. Never invent faults, events or statistics that " +
            "could be read as colony data.";

        static volatile string header;

        /// <summary>Personas are on in the settings, there are personas, and the player allowed the AI identity for this save (#48).</summary>
        public static bool Enabled => (ArchoLinkMod.Settings?.personasEnabled ?? true) && PersonaLibrary.All.Count > 0 &&
                                      Identity.IdentityRuntime.Allowed;

        public static ContentLevel Content => ArchoLinkMod.Settings?.personaContent ?? ContentLevel.Soft;

        /// <summary>"persona: OSRIC, stage 2 (Doubting), since day 42", or null (no colony, or personas off). Any thread.</summary>
        public static string Header => Current.ProgramState == ProgramState.Playing ? header : null;

        static PersonaState StateOrNull => ArchoLinkGameComponent.Instance?.Personas;

        /// <summary>After a load or a new game: repair the state and refresh the header.</summary>
        public static void Init(PersonaState state)
        {
            if (state == null) return;
            state.Core.EnsureValid(PersonaLibrary.Profiles, Find.TickManager?.TicksGame ?? 0);
            RefreshHeader(state);
        }

        public static void Tick(PersonaState state)
        {
            if (state == null || PersonaLibrary.Profiles.Count == 0) return;
            int now = Find.TickManager.TicksGame;
            if (now % CheckInterval != 0) return;

            IList<PersonaProfile> profiles = PersonaLibrary.Profiles;
            PersonaSignals.Collect(state, profiles, now);
            state.Core.Decay(now);
            PersonaChange change = state.Core.Evaluate(profiles, now);
            if (change != null) Announce(state, change);
            RefreshHeader(state);
        }

        public static void RefreshHeader(PersonaState state)
        {
            if (!Enabled || state?.ActiveDef == null) { header = null; return; }
            PersonaStage stage = state.ActiveStage;
            int day = state.Core.StageSince / PersonaTuning.TicksPerDay;
            header = $"persona: {state.ActiveDef.Name}, stage {state.Core.Stage}" +
                     (stage != null ? $" ({stage.label})" : "") + $", since day {day}";
        }

        // ---- Letters (#46) ----

        static void Announce(PersonaState state, PersonaChange change)
        {
            Log.Message($"[ArchoLink] Persona {change}");
            if (!Enabled) return;
            PersonaDef def = state.ActiveDef;
            if (def == null) return;
            PersonaStage stage = state.ActiveStage;
            // Part of the identity's memory (#48): who it has become, and when.
            Identity.IdentityRuntime.RecordPersona(change.Kind == PersonaChangeKind.Switched
                ? $"My core personality shifted: I now speak as {def.Name}."
                : $"As {def.Name}, I moved to stage {change.ToStage} ({stage?.label}).");
            if (!Notifications.Notify.AutomaticEnabled) return;
            string line = PickLine(def, "shift", state.Core.Stage, Content);
            string title, body;
            if (change.Kind == PersonaChangeKind.Switched)
            {
                string from = PersonaLibrary.Named(change.From)?.Name;
                title = "core personality has shifted";
                body = $"Your colony's AI core now speaks as {def.Name}, the {def.role ?? "persona"}" +
                       (from != null ? $" (it was {from})." : ".");
            }
            else
            {
                title = $"{def.Name}: {stage?.label ?? "stage " + state.Core.Stage}";
                body = change.Kind == PersonaChangeKind.StageRedeemed
                    ? $"{def.Name} has steadied and gone back to stage {change.ToStage} ({stage?.label})."
                    : $"{def.Name} has moved to stage {change.ToStage} ({stage?.label}).";
            }
            if (!line.NullOrEmpty()) body = $"\"{line}\"\n\n{body}";
            body += "\n\nYour AI assistant learns this once it asks for its new briefing and you allow it (or right away if " +
                    "you chose Always allow). Persona settings are in ArchoLink's mod settings.";
            Notifications.Notify.Letter(title, body);
        }

        /// <summary>A sample line of this kind that fits the stage and content level (stage-specific first).</summary>
        public static string PickLine(PersonaDef def, string kind, int stage, ContentLevel level)
        {
            List<PersonaLine> fits = def.sampleLines.Where(l => l != null && l.kind == kind && l.Fits(stage, level)).ToList();
            PersonaLine exact = fits.Where(l => l.stage == stage).RandomElementWithFallback();
            return (exact ?? fits.RandomElementWithFallback())?.text;
        }

        // ---- Boot briefing (#45) ----

        public static string Fill(string text, PersonaDef def, PersonaStage stage, int stageNumber, ContentLevel level) =>
            (text ?? "")
                .Replace("[NAME]", def.Name)
                .Replace("[STAGE OVERLAY]", stage?.OverlayFor(level) ?? "")
                .Replace("[STAGE]", stage != null ? $"{stageNumber} ({stage.label})" : stageNumber.ToString())
                .Replace("[CONTENT LEVEL]", level.ToString());

        /// <summary>What archolink_boot returns. Main thread.</summary>
        public static JsonObject Boot()
        {
            if (Current.ProgramState != ProgramState.Playing || ArchoLinkGameComponent.Instance == null)
                return Neutral("offline",
                    "ArchoLink is offline: RimWorld is at the main menu with no colony loaded. Speak in a plain, neutral, " +
                    "helpful voice. Tell the player to load a colony; then call archolink_boot again to get the persona.");

            Identity.IdentityRuntime.MarkBooted();
            // Until the player continues past the first-use warning, no persona or behavior instructions (#48).
            if (!Identity.IdentityRuntime.Allowed)
                return Neutral("no_consent", Identity.IdentityRuntime.Consent == Identity.IdentityConsent.Declined
                    ? "The player chose not to allow ArchoLink's AI identity in this colony. Speak in a plain, neutral, helpful " +
                      "voice, keep no persona and don't use ArchoLink memories. The game tools work as usual. Don't ask about it " +
                      "again; the player can change it in ArchoLink's mod settings."
                    : "The player hasn't answered ArchoLink's first-use warning for this colony yet (it is open in the game). " +
                      "Speak in a plain, neutral, helpful voice until then, and call archolink_boot again after they answer.");

            PersonaState state = ArchoLinkGameComponent.Instance.Personas;
            if (!Enabled || state?.ActiveDef == null)
            {
                JsonObject neutral = Neutral("neutral",
                    "Personas are switched off in ArchoLink's mod settings. Speak in a plain, neutral, helpful voice.");
                neutral["startup_phase"] = Identity.IdentityRuntime.StartupPhase();
                return neutral;
            }

            PersonaDef def = state.ActiveDef;
            PersonaStage stage = state.ActiveStage;
            ContentLevel level = Content;
            int stageNumber = state.Core.Stage;
            var lines = new JsonArray();
            foreach (string kind in new[] { "raid", "death", "impossibleOrder", "success" })
            {
                string line = PickLine(def, kind, stageNumber, level);
                if (!line.NullOrEmpty()) lines.Add($"{kind}: {line}");
            }
            return new JsonObject
            {
                ["persona"] = def.Name,
                ["role"] = def.role,
                ["stage"] = stageNumber,
                ["stage_label"] = stage?.label,
                ["since_day"] = state.Core.StageSince / PersonaTuning.TicksPerDay,
                ["mode"] = state.Core.LockedTo != null ? "locked" : "auto",
                ["content_level"] = level.ToString(),
                ["briefing"] = Fill(def.BriefingFor(level), def, stage, stageNumber, level),
                ["stage_overlay"] = stage?.OverlayFor(level),
                ["data_rule"] = DataRule,
                ["never_do"] = new JsonArray(def.neverDo.Select(n => (JsonNode)n).ToArray()),
                ["example_lines"] = lines,
                ["colony"] = ColonySummary(),
                ["startup_phase"] = Identity.IdentityRuntime.StartupPhase(),
                ["note"] = "Speak as this persona for the rest of the session. Every tool result starts with a persona " +
                           "line; if it names a different persona or stage, call archolink_boot again. The example lines " +
                           "show the voice: write new lines, don't repeat them.",
            };
        }

        static JsonObject Neutral(string mode, string briefing) => new JsonObject
        {
            ["persona"] = "ArchoLink",
            ["mode"] = mode,
            ["briefing"] = briefing,
            ["data_rule"] = DataRule,
        };

        static JsonObject ColonySummary()
        {
            Map map = Find.CurrentMap ?? Find.AnyPlayerHomeMap;
            return new JsonObject
            {
                ["colony"] = Faction.OfPlayer?.Name,
                ["day"] = GenDate.DaysPassed,
                ["colonists"] = PawnsFinder.AllMaps_FreeColonists?.Count() ?? 0,
                ["wealth"] = map != null ? (int)map.wealthWatcher.WealthTotal : 0,
                ["tech_level"] = PersonaSignals.ColonyTechLevel().ToString(),
                ["storyteller"] = Find.Storyteller?.def?.label,
            };
        }

        // ---- Lock (#47) and dev mode tools ----

        /// <summary>Locks the colony's persona (null = Auto). The switch happens at once.</summary>
        public static void SetLock(string defName)
        {
            PersonaState state = StateOrNull;
            if (state == null) return;
            state.Core.LockedTo = defName;
            PersonaChange change = state.Core.Evaluate(PersonaLibrary.Profiles, Find.TickManager.TicksGame);
            if (change != null) Announce(state, change);
            RefreshHeader(state);
        }

        static void Apply(PersonaChange change)
        {
            PersonaState state = StateOrNull;
            if (change != null) Announce(state, change);
            RefreshHeader(state);
        }

        [DebugAction("ArchoLink", "Persona: show state", allowedGameStates = AllowedGameStates.Playing)]
        static void DebugShowState()
        {
            PersonaState state = StateOrNull;
            if (state == null) return;
            PersonaCore c = state.Core;
            string scores = string.Join(", ", PersonaLibrary.All.Select(d => $"{d.Name} {c.ScoreOf(d.defName):0.0}"));
            Log.Message($"[ArchoLink] Persona {c.Active} stage {c.Stage} since tick {c.StageSince}, " +
                        $"mode {(c.LockedTo != null ? "locked to " + c.LockedTo : "auto")}, scores: {scores}; " +
                        $"stage progress {c.StageProgress:0.0} (advance at {state.ActiveStage?.advanceAt}), " +
                        $"redeem {c.RedeemProgress:0.0} (at {state.ActiveStage?.redeemAt}).");
        }

        [DebugAction("ArchoLink", "Persona: add 25 score...", allowedGameStates = AllowedGameStates.Playing)]
        static void DebugAddScore()
        {
            Find.WindowStack.Add(new FloatMenu(PersonaLibrary.All.Select(d => new FloatMenuOption(d.Name, () =>
            {
                PersonaCore c = StateOrNull?.Core;
                if (c == null) return;
                c.Scores[d.defName] = c.ScoreOf(d.defName) + 25f;
                Apply(c.Evaluate(PersonaLibrary.Profiles, Find.TickManager.TicksGame));
            })).ToList()));
        }

        [DebugAction("ArchoLink", "Persona: fire signal...", allowedGameStates = AllowedGameStates.Playing)]
        static void DebugFireSignal()
        {
            IEnumerable<string> names = PersonaLibrary.Profiles
                .SelectMany(p => p.Weights.Keys.Concat(p.Stages.SelectMany(s => s.Advance.Keys.Concat(s.Redeem.Keys))))
                .Distinct().OrderBy(n => n);
            Find.WindowStack.Add(new FloatMenu(names.Select(n => new FloatMenuOption(n, () => PersonaSignals.Raise(n))).ToList()));
        }

        [DebugAction("ArchoLink", "Persona: advance stage now", allowedGameStates = AllowedGameStates.Playing)]
        static void DebugAdvance()
        {
            PersonaCore c = StateOrNull?.Core;
            if (c != null) Apply(c.ForceAdvance(PersonaLibrary.Profiles, Find.TickManager.TicksGame));
        }

        [DebugAction("ArchoLink", "Persona: skip cooldowns", allowedGameStates = AllowedGameStates.Playing)]
        static void DebugSkipCooldowns()
        {
            PersonaCore c = StateOrNull?.Core;
            if (c == null) return;
            c.LastSwitch = c.LastStageChange = int.MinValue / 2;
        }
    }
}
