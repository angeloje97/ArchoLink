using System.Collections.Generic;
using Verse;

namespace ArchoLink.Changes
{
    /// <summary>
    /// One small, undoable edit to the game, such as "James Scotti's Cooking priority: 3 to 1".
    /// A tool that changes the game builds one Change per thing it edits and hands the list to
    /// <see cref="ChangeLog.Apply"/>, which writes them, logs them and makes them undoable.
    ///
    /// A Change remembers both values (before and after), so it can move the game either way:
    /// <see cref="SetTo"/>(false) restores the old value (undo), SetTo(true) writes the new one
    /// (first run and redo).
    ///
    /// Changes are saved inside the save game, so every subclass needs:
    ///  - a public constructor with no parameters (the loader uses it), and
    ///  - an ExposeData that saves every field it needs. Store ids and Defs, not live objects
    ///    (a colonist may die or leave before the save is loaded again); look them up when needed.
    /// </summary>
    public abstract class Change : IExposable
    {
        /// <summary>What was changed, e.g. "James Scotti: Cooking". Shown in the log window and to the AI.</summary>
        public abstract string Label { get; }

        /// <summary>The old value as text, e.g. "3".</summary>
        public abstract string BeforeText { get; }

        /// <summary>The new value as text, e.g. "1".</summary>
        public abstract string AfterText { get; }

        /// <summary>The value the game has right now, as text. Used to explain conflicts.</summary>
        public abstract string CurrentText { get; }

        /// <summary>
        /// Null when the target still exists and can be changed. Otherwise a short reason, such as
        /// "James Scotti is dead", and the change is skipped with that explanation.
        /// </summary>
        public virtual string Unavailable => null;

        /// <summary>True if the game currently holds the after value (after = true) or the before value (after = false).</summary>
        public abstract bool IsAt(bool after);

        /// <summary>Writes the after value (after = true) or the before value (after = false) into the game.</summary>
        public abstract void SetTo(bool after);

        public abstract void ExposeData();

        /// <summary>
        /// Optional. A key naming something this change brings into existence, e.g. "policy:apparel:5" for
        /// creating apparel policy 5. Later actions whose <see cref="DependsOnKeys"/> include it are grouped
        /// under this change's action as its children (undoing the parent undoes them too).
        /// </summary>
        public virtual string CreatesKey => null;

        /// <summary>Optional. Keys of things this change needs to exist, e.g. the policy it edits.</summary>
        public virtual IEnumerable<string> DependsOnKeys => null;

        public override string ToString() => $"{Label}: {BeforeText} -> {AfterText}";
    }
}
