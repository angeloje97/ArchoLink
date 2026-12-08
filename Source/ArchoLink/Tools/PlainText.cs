using Verse;

namespace ArchoLink.Tools
{
    /// <summary>Turns game text into plain text the AI can read.</summary>
    public static class PlainText
    {
        /// <summary>
        /// Removes RimWorld's rich-text markup such as &lt;color=#66B3FF&gt;...&lt;/color&gt; or &lt;b&gt;,
        /// which some mods put into labels, and trims spaces. Null stays null.
        /// </summary>
        public static string Plain(string text) => text?.StripTags().Trim();

        public static string Plain(TaggedString text) => Plain(text.RawText);

        /// <summary>
        /// A pawn's current activity as the inspect pane shows it, e.g. "Sleeping" instead of "sleeping.".
        /// </summary>
        public static string Activity(Pawn pawn)
        {
            string report = Plain(pawn.jobs?.curDriver?.GetReport());
            if (string.IsNullOrEmpty(report)) return null;
            return report.TrimEnd('.', ' ').CapitalizeFirst();
        }
    }
}
