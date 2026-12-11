using System;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace ArchoLink.Personas
{
    /// <summary>How dark a persona may get (issue #41). Soft is the default.</summary>
    public enum ContentLevel { Soft, Dark, Unhinged }

    /// <summary>
    /// One AI persona, as data (issue #42). Other mods can add personas with their own PersonaDef XML;
    /// ArchoLink's own are in 1.7/Defs/PersonaDefs. Names live here, never in code. Placeholders in the
    /// briefing and overlays: [NAME], [STAGE], [STAGE OVERLAY], [CONTENT LEVEL].
    /// A persona missing a required field is logged once and skipped (see PersonaLibrary).
    /// </summary>
    public class PersonaDef : Def
    {
        /// <summary>The name the AI uses for itself, e.g. CLARENT. Required.</summary>
        public string displayName;
        /// <summary>One or two words for menus, e.g. "companion".</summary>
        public string role;
        /// <summary>The persona a new colony (or one whose persona was removed) starts with.</summary>
        public bool isDefault;

        /// <summary>The boot briefing (under about 120 words), Soft content. Required.</summary>
        public string briefing;
        /// <summary>Optional briefing for Dark content; falls back to the Soft one.</summary>
        public string briefingDark;
        /// <summary>Optional briefing for Unhinged content; falls back to Dark, then Soft.</summary>
        public string briefingUnhinged;

        /// <summary>Tone rules for every stage. Required.</summary>
        public List<string> toneRules = new List<string>();
        /// <summary>The arc, stage 1 first. At least one is required.</summary>
        public List<PersonaStage> stages = new List<PersonaStage>();
        /// <summary>How it addresses the player, colonists, prisoners, raiders, traders and so on.</summary>
        public List<PersonaAddress> addressing = new List<PersonaAddress>();
        /// <summary>How it reacts to RimWorld events.</summary>
        public List<PersonaReaction> reactions = new List<PersonaReaction>();
        /// <summary>What breaks the voice or must never be said.</summary>
        public List<string> neverDo = new List<string>();
        /// <summary>Original example lines, for the AI's few-shot examples and stage letters. Required.</summary>
        public List<PersonaLine> sampleLines = new List<PersonaLine>();
        /// <summary>How much each signal (issue #44) moves this persona's score. Required.</summary>
        public List<PersonaSignalWeight> signalWeights = new List<PersonaSignalWeight>();

        public string Name => displayName.NullOrEmpty() ? label ?? defName : displayName;

        public string BriefingFor(ContentLevel level) => level switch
        {
            ContentLevel.Unhinged => FirstSet(briefingUnhinged, briefingDark, briefing),
            ContentLevel.Dark => FirstSet(briefingDark, briefing),
            _ => briefing,
        };

        internal static string FirstSet(params string[] options) => options.FirstOrDefault(o => !o.NullOrEmpty()) ?? "";

        /// <summary>The required fields this Def is missing, in words (empty when it's complete).</summary>
        public List<string> MissingFields()
        {
            var missing = new List<string>();
            if (displayName.NullOrEmpty()) missing.Add("displayName");
            if (briefing.NullOrEmpty()) missing.Add("briefing");
            if (toneRules.NullOrEmpty()) missing.Add("toneRules");
            if (stages.NullOrEmpty()) missing.Add("stages");
            if (sampleLines.NullOrEmpty()) missing.Add("sampleLines");
            if (signalWeights.NullOrEmpty()) missing.Add("signalWeights");
            for (int i = 0; i < (stages?.Count ?? 0); i++)
            {
                if (stages[i] == null || stages[i].label.NullOrEmpty()) missing.Add($"stages[{i + 1}].label");
                if (stages[i] == null || stages[i].overlay.NullOrEmpty()) missing.Add($"stages[{i + 1}].overlay");
            }
            return missing;
        }

        /// <summary>The scoring rules' view of this persona.</summary>
        public PersonaProfile ToProfile() => new PersonaProfile
        {
            Id = defName,
            IsDefault = isDefault,
            Weights = Sum(signalWeights),
            Stages = stages.Select(s => new StageProfile
            {
                Advance = Sum(s.advanceSignals),
                AdvanceAt = s.advanceAt,
                Redeem = Sum(s.redeemSignals),
                RedeemAt = s.redeemAt,
                RedeemTo = s.redeemTo,
            }).ToList(),
        };

        static Dictionary<string, float> Sum(List<PersonaSignalWeight> list)
        {
            var d = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (PersonaSignalWeight w in list ?? new List<PersonaSignalWeight>())
                if (w != null && !w.signal.NullOrEmpty())
                    d[w.signal] = (d.TryGetValue(w.signal, out float v) ? v : 0f) + w.weight;
            return d;
        }
    }

    public class PersonaStage
    {
        public string label;
        /// <summary>The overlay sent in the briefing at this stage (Soft content). Required.</summary>
        public string overlay;
        public string overlayDark;
        public string overlayUnhinged;
        /// <summary>What moves the colony into the next stage, in words (for the README and dev tools).</summary>
        public string triggerNote;
        public List<PersonaSignalWeight> advanceSignals = new List<PersonaSignalWeight>();
        public float advanceAt;
        public List<PersonaSignalWeight> redeemSignals = new List<PersonaSignalWeight>();
        public float redeemAt;
        public int redeemTo = 1;

        public string OverlayFor(ContentLevel level) => level switch
        {
            ContentLevel.Unhinged => PersonaDef.FirstSet(overlayUnhinged, overlayDark, overlay),
            ContentLevel.Dark => PersonaDef.FirstSet(overlayDark, overlay),
            _ => overlay,
        };
    }

    public class PersonaAddress
    {
        public string who;
        public string how;
    }

    public class PersonaReaction
    {
        public string trigger;
        public string reaction;
    }

    public class PersonaLine
    {
        /// <summary>raid, death, impossibleOrder, success, smallTalk, shift (stage letters), ...</summary>
        public string kind;
        /// <summary>The stage it belongs to; 0 means any stage.</summary>
        public int stage;
        /// <summary>Lowest content level it may be used at (Soft = everywhere).</summary>
        public ContentLevel minLevel = ContentLevel.Soft;
        /// <summary>Highest content level it may be used at (a Soft-only softened line sets Soft).</summary>
        public ContentLevel maxLevel = ContentLevel.Unhinged;
        public string text;

        public bool Fits(int atStage, ContentLevel level) =>
            (stage == 0 || stage == atStage) && level >= minLevel && level <= maxLevel && !text.NullOrEmpty();
    }

    public class PersonaSignalWeight
    {
        public string signal;
        public float weight;
    }

    /// <summary>
    /// The personas that loaded correctly. Built once, after Defs load; each incomplete Def is logged
    /// once as an [ArchoLink] error and left out.
    /// </summary>
    public static class PersonaLibrary
    {
        static List<PersonaDef> valid;
        static List<PersonaProfile> profiles;

        public static List<PersonaDef> All
        {
            get
            {
                if (valid == null) Build();
                return valid;
            }
        }

        public static List<PersonaProfile> Profiles
        {
            get
            {
                if (profiles == null) Build();
                return profiles;
            }
        }

        public static PersonaDef Named(string defName) => All.FirstOrDefault(d => d.defName == defName);

        static void Build()
        {
            var list = new List<PersonaDef>();
            foreach (PersonaDef def in DefDatabase<PersonaDef>.AllDefsListForReading)
            {
                List<string> missing = def.MissingFields();
                if (missing.Count > 0)
                {
                    Log.Error($"[ArchoLink] Persona \"{def.defName}\" was skipped: it is missing {string.Join(", ", missing)}.");
                    continue;
                }
                list.Add(def);
            }
            if (list.Count == 0 && DefDatabase<PersonaDef>.DefCount > 0)
                Log.Error("[ArchoLink] No complete persona loaded; personas are off for this session.");
            valid = list;
            profiles = list.Select(d => d.ToProfile()).ToList();
        }
    }
}
