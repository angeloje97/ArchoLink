using System;
using System.Collections.Generic;
using System.Linq;

namespace ArchoLink.Personas
{
    /// <summary>
    /// A persona as the scoring rules see it: its id (the Def name), how much each signal moves its
    /// score, and each stage's advance and redemption triggers. Built from a PersonaDef; plain C# so the
    /// rules can be tested outside the game.
    /// </summary>
    public sealed class PersonaProfile
    {
        public string Id;
        public bool IsDefault;
        public Dictionary<string, float> Weights = new Dictionary<string, float>();
        /// <summary>Stage 1 is Stages[0].</summary>
        public List<StageProfile> Stages = new List<StageProfile>();
    }

    public sealed class StageProfile
    {
        public Dictionary<string, float> Advance = new Dictionary<string, float>();
        /// <summary>Progress needed to move to the next stage; 0 means this stage never advances.</summary>
        public float AdvanceAt;
        public Dictionary<string, float> Redeem = new Dictionary<string, float>();
        /// <summary>Redemption progress needed to go back to <see cref="RedeemTo"/>; 0 means no redemption here.</summary>
        public float RedeemAt;
        /// <summary>The stage (1-based) a redemption returns to.</summary>
        public int RedeemTo = 1;
    }

    /// <summary>The switch and stage rules (issue #43). Times are game ticks; a day is 60,000 ticks.</summary>
    public sealed class PersonaTuning
    {
        public const int TicksPerDay = 60000;
        /// <summary>Scores and stage progress halve over this many days, so the persona follows the colony's current era.</summary>
        public float HalfLifeDays = 15f;
        /// <summary>A persona needs at least this score to take over.</summary>
        public float SwitchThreshold = 20f;
        /// <summary>...and must lead the active persona by this much.</summary>
        public float SwitchMargin = 5f;
        public float SwitchCooldownDays = 5f;
        public float StageCooldownDays = 3f;
    }

    public enum PersonaChangeKind { Switched, StageAdvanced, StageRedeemed }

    public sealed class PersonaChange
    {
        public PersonaChangeKind Kind;
        public string From, To;
        public int FromStage, ToStage;
        public override string ToString() => $"{Kind}: {From} {FromStage} -> {To} {ToStage}";
    }

    /// <summary>
    /// The persona state of one colony (issue #43): active persona, stage, scores, cooldowns and the
    /// Auto / Lock choice. PersonaState saves it with the game. Signals (issue #44) go in through
    /// <see cref="AddSignal"/>; <see cref="Evaluate"/> applies at most one change per call.
    /// </summary>
    public sealed class PersonaCore
    {
        const int Never = int.MinValue / 2;

        public string Active;
        public int Stage = 1;
        public int StageSince;
        public int LastSwitch = Never;
        public int LastStageChange = Never;
        public int LastDecay;
        /// <summary>Null means Auto; otherwise the persona id the player locked to.</summary>
        public string LockedTo;
        public Dictionary<string, float> Scores = new Dictionary<string, float>();
        public float StageProgress;
        public float RedeemProgress;

        public PersonaTuning Tuning = new PersonaTuning();

        public static PersonaProfile DefaultOf(IList<PersonaProfile> profiles) =>
            profiles.FirstOrDefault(p => p.IsDefault) ?? profiles.FirstOrDefault();

        /// <summary>
        /// Repairs the state against the loaded personas: a missing or removed persona becomes the default,
        /// the stage is kept in range, and a lock to a persona that no longer exists becomes Auto.
        /// Returns true if anything changed.
        /// </summary>
        public bool EnsureValid(IList<PersonaProfile> profiles, int now)
        {
            if (profiles.Count == 0) return false;
            bool changed = false;
            if (LockedTo != null && profiles.All(p => p.Id != LockedTo)) { LockedTo = null; changed = true; }
            PersonaProfile active = profiles.FirstOrDefault(p => p.Id == Active);
            if (active == null)
            {
                active = DefaultOf(profiles);
                Active = active.Id;
                Stage = 1;
                StageSince = now;
                StageProgress = RedeemProgress = 0f;
                changed = true;
            }
            int max = Math.Max(1, active.Stages.Count);
            if (Stage < 1 || Stage > max) { Stage = Math.Min(Math.Max(Stage, 1), max); changed = true; }
            Scores ??= new Dictionary<string, float>();
            return changed;
        }

        /// <summary>One signal: moves every persona's score by its weight, and the active stage's progress.</summary>
        public void AddSignal(IList<PersonaProfile> profiles, string signal, float amount = 1f)
        {
            if (string.IsNullOrEmpty(signal) || amount == 0f) return;
            foreach (PersonaProfile p in profiles)
            {
                if (!p.Weights.TryGetValue(signal, out float w) || w == 0f) continue;
                Scores.TryGetValue(p.Id, out float s);
                Scores[p.Id] = Math.Max(0f, s + w * amount);
            }
            StageProfile stage = CurrentStage(profiles);
            if (stage == null) return;
            if (stage.Advance.TryGetValue(signal, out float a)) StageProgress = Math.Max(0f, StageProgress + a * amount);
            if (stage.Redeem.TryGetValue(signal, out float r)) RedeemProgress = Math.Max(0f, RedeemProgress + r * amount);
        }

        public StageProfile CurrentStage(IList<PersonaProfile> profiles)
        {
            PersonaProfile p = profiles.FirstOrDefault(x => x.Id == Active);
            return p != null && Stage >= 1 && Stage <= p.Stages.Count ? p.Stages[Stage - 1] : null;
        }

        /// <summary>Older signals fade: scores and stage progress halve every HalfLifeDays.</summary>
        public void Decay(int now)
        {
            int elapsed = now - LastDecay;
            if (elapsed <= 0) { LastDecay = Math.Min(LastDecay, now); return; }
            LastDecay = now;
            if (Tuning.HalfLifeDays <= 0f) return;
            float factor = (float)Math.Pow(0.5, elapsed / (Tuning.HalfLifeDays * PersonaTuning.TicksPerDay));
            foreach (string k in Scores.Keys.ToList()) Scores[k] *= factor;
            StageProgress *= factor;
            RedeemProgress *= factor;
        }

        public float ScoreOf(string id) => Scores.TryGetValue(id, out float s) ? s : 0f;

        bool Cooled(int last, float days, int now) => (long)now - last >= (long)(days * PersonaTuning.TicksPerDay);

        /// <summary>
        /// Applies at most one change: a lock (immediately), else a persona switch (threshold, margin and
        /// cooldown), else a stage advance or redemption (stage cooldown). Returns null when nothing changes.
        /// </summary>
        public PersonaChange Evaluate(IList<PersonaProfile> profiles, int now)
        {
            if (profiles.Count == 0) return null;
            EnsureValid(profiles, now);

            if (LockedTo != null)
            {
                if (Active != LockedTo) return SwitchTo(LockedTo, now);
            }
            else
            {
                PersonaProfile best = profiles.OrderByDescending(p => ScoreOf(p.Id)).ThenBy(p => p.Id, StringComparer.Ordinal).First();
                if (best.Id != Active &&
                    ScoreOf(best.Id) >= Tuning.SwitchThreshold &&
                    ScoreOf(best.Id) >= ScoreOf(Active) + Tuning.SwitchMargin &&
                    Cooled(LastSwitch, Tuning.SwitchCooldownDays, now))
                    return SwitchTo(best.Id, now);
            }

            StageProfile stage = CurrentStage(profiles);
            if (stage == null || !Cooled(LastStageChange, Tuning.StageCooldownDays, now)) return null;
            int count = profiles.First(p => p.Id == Active).Stages.Count;
            if (stage.RedeemAt > 0f && RedeemProgress >= stage.RedeemAt)
            {
                int to = Math.Min(Math.Max(stage.RedeemTo, 1), count);
                if (to < Stage) return SetStage(to, PersonaChangeKind.StageRedeemed, now);
            }
            if (stage.AdvanceAt > 0f && StageProgress >= stage.AdvanceAt && Stage < count)
                return SetStage(Stage + 1, PersonaChangeKind.StageAdvanced, now);
            return null;
        }

        /// <summary>For dev mode: move to the next stage now, ignoring progress and cooldown.</summary>
        public PersonaChange ForceAdvance(IList<PersonaProfile> profiles, int now)
        {
            EnsureValid(profiles, now);
            int count = profiles.First(p => p.Id == Active).Stages.Count;
            return Stage < count ? SetStage(Stage + 1, PersonaChangeKind.StageAdvanced, now) : null;
        }

        PersonaChange SwitchTo(string id, int now)
        {
            var change = new PersonaChange { Kind = PersonaChangeKind.Switched, From = Active, FromStage = Stage, To = id, ToStage = 1 };
            Active = id;
            Stage = 1;
            StageSince = now;
            LastSwitch = now;
            LastStageChange = now;
            StageProgress = RedeemProgress = 0f;
            return change;
        }

        PersonaChange SetStage(int stage, PersonaChangeKind kind, int now)
        {
            var change = new PersonaChange { Kind = kind, From = Active, FromStage = Stage, To = Active, ToStage = stage };
            Stage = stage;
            StageSince = now;
            LastStageChange = now;
            StageProgress = RedeemProgress = 0f;
            return change;
        }
    }
}
