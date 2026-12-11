using System.Collections.Generic;
using Verse;

namespace ArchoLink.Identity
{
    /// <summary>The player's answer to the first-use warning, for one save (issue #48).</summary>
    public enum IdentityConsent
    {
        /// <summary>Not asked yet (a new save, or a save from before #48): the warning shows on load.</summary>
        Unanswered = 0,
        /// <summary>The player pressed Continue: personas and memories are on for this save.</summary>
        Allowed = 1,
        /// <summary>The player pressed Cancel: the AI gets no persona or behavior-changing instructions.</summary>
        Declined = 2,
    }

    /// <summary>
    /// One memory the AI's in-game identity keeps (issue #48 Section 3): a meaningful event, a relationship,
    /// a preference or a goal. Saved with the colony; it holds pawn ids and plain text, never live references.
    /// </summary>
    public class AiMemory : IExposable
    {
        public const string Event = "event";
        public const string Relationship = "relationship";
        public const string Preference = "preference";
        public const string Goal = "goal";
        public static readonly string[] Kinds = { Event, Relationship, Preference, Goal };

        public int id;
        /// <summary>Game tick it was recorded (TicksGame).</summary>
        public int tick;
        /// <summary>The in-game date, for reading ("5th of Aprimay, 5501").</summary>
        public string date;
        public string kind = Event;
        public string text;
        /// <summary>"game" (recorded by ArchoLink from an event) or "ai" (the assistant asked to remember it).</summary>
        public string source = "game";
        /// <summary>1 (minor) to 3 (major): breaks ties when choosing which memories to retrieve or keep.</summary>
        public int importance = 1;
        public List<string> pawnIds = new List<string>();

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref tick, "tick");
            Scribe_Values.Look(ref date, "date");
            Scribe_Values.Look(ref kind, "kind", Event);
            Scribe_Values.Look(ref text, "text");
            Scribe_Values.Look(ref source, "source", "game");
            Scribe_Values.Look(ref importance, "importance", 1);
            Scribe_Collections.Look(ref pawnIds, "pawnIds", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) pawnIds ??= new List<string>();
        }
    }

    /// <summary>
    /// The save's consent answer and the AI's memories (issue #48), kept in ArchoLinkGameComponent like the
    /// change log. Missing data (an older save, or ArchoLink added mid-game) loads as "not asked yet" with no
    /// memories, and removing ArchoLink leaves the save loadable.
    /// </summary>
    public class IdentityState : IExposable
    {
        public IdentityConsent consent = IdentityConsent.Unanswered;
        /// <summary>When the player answered (TicksGame), or -1.</summary>
        public int consentTick = -1;
        /// <summary>The player switched memory off for this save: nothing new is recorded or retrieved.</summary>
        public bool memoryOff;
        public int nextMemoryId = 1;
        public List<AiMemory> memories = new List<AiMemory>();

        public void ExposeData()
        {
            Scribe_Values.Look(ref consent, "consent", IdentityConsent.Unanswered);
            Scribe_Values.Look(ref consentTick, "consentTick", -1);
            Scribe_Values.Look(ref memoryOff, "memoryOff", false);
            Scribe_Values.Look(ref nextMemoryId, "nextMemoryId", 1);
            Scribe_Collections.Look(ref memories, "memories", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                memories ??= new List<AiMemory>();
                memories.RemoveAll(m => m == null || string.IsNullOrEmpty(m.text));
            }
        }
    }
}
