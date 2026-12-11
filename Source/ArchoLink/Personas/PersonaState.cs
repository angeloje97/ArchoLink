using System.Collections.Generic;
using Verse;

namespace ArchoLink.Personas
{
    /// <summary>
    /// One colony's persona state, saved in ArchoLinkGameComponent (issue #43). It saves Def names and
    /// numbers only, never object references, so a save made before personas loads the default persona,
    /// a removed persona mod falls back to the default, and removing ArchoLink leaves the save loadable.
    /// </summary>
    public class PersonaState : IExposable
    {
        public PersonaCore Core = new PersonaCore();
        /// <summary>Signal collectors' bookkeeping (issue #44): the newest tale and change log ids already counted.</summary>
        public int lastTaleId = -1;
        public int lastChangeId = -1;
        public int lastFeaturesOff = -1;
        public int lastDailyTick = -1;

        public PersonaDef ActiveDef => PersonaLibrary.Named(Core.Active);

        public int StageOf => Core.Stage;

        public PersonaStage ActiveStage
        {
            get
            {
                PersonaDef def = ActiveDef;
                return def != null && Core.Stage >= 1 && Core.Stage <= def.stages.Count ? def.stages[Core.Stage - 1] : null;
            }
        }

        public void ExposeData()
        {
            string active = Core.Active, lockedTo = Core.LockedTo;
            int stage = Core.Stage, stageSince = Core.StageSince, lastSwitch = Core.LastSwitch,
                lastStage = Core.LastStageChange, lastDecay = Core.LastDecay;
            float progress = Core.StageProgress, redeem = Core.RedeemProgress;
            Dictionary<string, float> scores = Core.Scores;

            Scribe_Values.Look(ref active, "active");
            Scribe_Values.Look(ref lockedTo, "lockedTo");
            Scribe_Values.Look(ref stage, "stage", 1);
            Scribe_Values.Look(ref stageSince, "stageSince");
            Scribe_Values.Look(ref lastSwitch, "lastSwitch", int.MinValue / 2);
            Scribe_Values.Look(ref lastStage, "lastStageChange", int.MinValue / 2);
            Scribe_Values.Look(ref lastDecay, "lastDecay");
            Scribe_Values.Look(ref progress, "stageProgress");
            Scribe_Values.Look(ref redeem, "redeemProgress");
            Scribe_Collections.Look(ref scores, "scores", LookMode.Value, LookMode.Value);
            Scribe_Values.Look(ref lastTaleId, "lastTaleId", -1);
            Scribe_Values.Look(ref lastChangeId, "lastChangeId", -1);
            Scribe_Values.Look(ref lastFeaturesOff, "lastFeaturesOff", -1);
            Scribe_Values.Look(ref lastDailyTick, "lastDailyTick", -1);

            if (Scribe.mode == LoadSaveMode.LoadingVars || Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                Core.Active = active;
                Core.LockedTo = lockedTo;
                Core.Stage = stage;
                Core.StageSince = stageSince;
                Core.LastSwitch = lastSwitch;
                Core.LastStageChange = lastStage;
                Core.LastDecay = lastDecay;
                Core.StageProgress = progress;
                Core.RedeemProgress = redeem;
                Core.Scores = scores ?? new Dictionary<string, float>();
            }
        }
    }
}
