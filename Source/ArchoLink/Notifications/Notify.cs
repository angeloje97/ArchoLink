using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ArchoLink.Notifications
{
    public enum Tone { Neutral, Positive, Negative, Warning }

    /// <summary>
    /// The shared way for ArchoLink to tell the player something in-game (issue #10).
    /// RimWorld has two channels:
    ///  - Messages: the short text in the top-left corner that fades after a few seconds.
    ///  - Letters: the envelope icons on the right edge of the screen; click one to read the full text.
    ///    A letter can point at a colonist, and its "jump to" button takes the camera there.
    /// Everything sent here starts with "ArchoLink:" so the player knows it came from their AI assistant.
    /// Call on the main thread only (inside MainThread.Run, or from code the change log runs).
    /// </summary>
    public static class Notify
    {
        public const string Prefix = "ArchoLink: ";

        /// <summary>Notifications ArchoLink sends by itself after tools change something.</summary>
        public static bool AutomaticEnabled => ArchoLinkMod.Settings?.notifyFromTools ?? true;

        /// <summary>Notifications the AI sends on purpose with notify_player.</summary>
        public static bool DirectEnabled => ArchoLinkMod.Settings?.notifyFromAI ?? true;

        public static void Message(string text, Tone tone = Tone.Neutral, Thing lookTarget = null)
        {
            MessageTypeDef type = tone switch
            {
                Tone.Positive => MessageTypeDefOf.PositiveEvent,
                Tone.Negative => MessageTypeDefOf.NegativeEvent,
                Tone.Warning => MessageTypeDefOf.CautionInput,
                _ => MessageTypeDefOf.NeutralEvent,
            };
            string full = Prefix + text;
            if (lookTarget != null && lookTarget.Spawned)
                Messages.Message(full, new LookTargets(lookTarget), type, historical: true);
            else
                Messages.Message(full, type, historical: true);
        }

        public static void Letter(string title, string body, Tone tone = Tone.Neutral, IEnumerable<Thing> lookTargets = null)
        {
            LetterDef def = tone switch
            {
                Tone.Positive => LetterDefOf.PositiveEvent,
                Tone.Negative => LetterDefOf.NegativeEvent,
                Tone.Warning => LetterDefOf.ThreatSmall,
                _ => LetterDefOf.NeutralEvent,
            };
            List<Thing> targets = lookTargets?.Where(t => t != null).ToList();
            Find.LetterStack.ReceiveLetter(
                Prefix + title,
                body + "\n\n(Sent by your AI assistant through ArchoLink.)",
                def,
                targets != null && targets.Count > 0 ? new LookTargets(targets) : LookTargets.Invalid);
        }
    }
}
