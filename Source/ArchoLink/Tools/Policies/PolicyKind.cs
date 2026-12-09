using System;
using System.Collections.Generic;
using System.Linq;
using ArchoLink.Mcp;
using RimWorld;
using Verse;

namespace ArchoLink.Tools.Policies
{
    /// <summary>
    /// The four kinds of colonist policy in the Assign tab: apparel (called "outfits" in older versions),
    /// food, drug and reading. RimWorld keeps each kind in its own database with its own classes, so this
    /// class hides those differences: the tools ask a PolicyKind to list, find, create or assign a policy
    /// and don't care which kind it is.
    ///
    /// How the game stores them:
    ///  - apparel, food: a ThingFilter (the tree of tick boxes) of allowed items. Apparel filters also
    ///    have hit point and quality limits; the game only shows those for apparel.
    ///  - reading: a filter of allowed books plus a second filter of allowed book effects.
    ///  - drug: no filter; a row per drug with "for addiction", "for joy", "scheduled" and so on.
    /// Every policy has a number id (unique within its kind) and a label (its name).
    /// The first policy in a database's list is the default one new colonists get.
    /// </summary>
    public abstract class PolicyKind
    {
        public static readonly PolicyKind Apparel = new ApparelKind();
        public static readonly PolicyKind Food = new FoodKind();
        public static readonly PolicyKind Drug = new DrugKind();
        public static readonly PolicyKind Reading = new ReadingKind();
        public static readonly PolicyKind[] All = { Apparel, Food, Drug, Reading };

        /// <summary>"apparel", "food", "drug" or "reading": the value tools take and return.</summary>
        public abstract string Key { get; }

        /// <summary>"Apparel", "Food"...: for labels like "Food policy 'Lavish'".</summary>
        public string Title => Key.CapitalizeFirst();

        protected abstract string[] Aliases { get; }

        public static string KeysText => string.Join(", ", All.Select(k => k.Key));

        public static PolicyKind Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new McpToolException($"Pass a policy kind: {KeysText}.");
            string t = text.Trim().ToLowerInvariant();
            if (t.EndsWith(" policy")) t = t.Substring(0, t.Length - 7);
            return All.FirstOrDefault(k => k.Key == t || k.Aliases.Contains(t))
                   ?? throw new McpToolException($"Unknown policy kind '{text}'. Kinds: {KeysText}.");
        }

        /// <summary>For loading saved changes; null if the key is unknown.</summary>
        public static PolicyKind FromKey(string key) => All.FirstOrDefault(k => k.Key == key);

        // ---- the policy list ----------------------------------------------------------------

        public abstract List<Policy> Policies();
        public abstract void Insert(Policy policy, int index);
        public abstract void Remove(Policy policy);

        /// <summary>Makes a new policy with the game's defaults for a new one and adds it to the list.</summary>
        public abstract Policy MakeNew();

        public Policy Default => Policies().FirstOrDefault();
        public Policy ById(int id) => Policies().FirstOrDefault(p => p.id == id);
        public int IndexOf(Policy policy) => Policies().IndexOf(policy);

        /// <summary>
        /// Finds a policy by id or name, ignoring case. Refuses names that fit more than one policy
        /// (the game allows two policies with the same name).
        /// </summary>
        public Policy Find(string nameOrId)
        {
            if (string.IsNullOrWhiteSpace(nameOrId))
                throw new McpToolException($"Pass a {Key} policy name or id. Call list_policies to see them.");
            string wanted = nameOrId.Trim();
            List<Policy> all = Policies();

            List<Policy> matches = all.Where(p => string.Equals(PlainText.Plain(p.label), wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0 && int.TryParse(wanted, out int id))
                matches = all.Where(p => p.id == id).ToList();

            if (matches.Count == 1) return matches[0];
            if (matches.Count > 1)
                throw new McpToolException(
                    $"'{nameOrId}' fits more than one {Key} policy: {string.Join(", ", matches.Select(Describe))}. Use the id.");
            throw new McpToolException(
                $"No {Key} policy called '{nameOrId}'. {Title} policies: {string.Join(", ", all.Select(Describe))}.");
        }

        public static string Describe(Policy p) => $"{PlainText.Plain(p.label)} (id {p.id})";

        // ---- colonists ------------------------------------------------------------------------

        /// <summary>The colonist's policy of this kind, or null if they can't have one (e.g. some mutants).</summary>
        public abstract Policy Get(Pawn pawn);
        public abstract void Set(Pawn pawn, Policy policy);

        // ---- items ----------------------------------------------------------------------------

        List<ThingDef> universe;

        /// <summary>Every item this kind of policy can allow or forbid, the same list the game's policy window shows.</summary>
        public List<ThingDef> Items => universe ??= BuildItems().Distinct().OrderBy(d => ItemLabel(d)).ToList();

        protected abstract IEnumerable<ThingDef> BuildItems();

        /// <summary>
        /// The filter of items for apparel, food and reading (books) policies. Null for drug policies,
        /// which have per-drug settings instead.
        /// </summary>
        public abstract ThingFilter ItemFilter(Policy policy);

        /// <summary>
        /// Does the policy allow the item? For drug policies "allowed" means colonists may take it for
        /// joy or on a schedule; taking it only to ease an addiction doesn't count.
        /// </summary>
        public virtual bool Allows(Policy policy, ThingDef item) => ItemFilter(policy).Allows(item);

        /// <summary>The filter that holds this kind's special filters ("Allow rotten", book effects), or null.</summary>
        public virtual ThingFilter SpecialFilterTarget(Policy policy) => ItemFilter(policy);

        List<SpecialThingFilterDef> specialFilters;

        /// <summary>The extra on/off switches the game shows in this kind's policy window.</summary>
        public List<SpecialThingFilterDef> SpecialFilters => specialFilters ??= BuildSpecialFilters().ToList();

        protected virtual IEnumerable<SpecialThingFilterDef> BuildSpecialFilters()
        {
            HashSet<string> hidden = HiddenSpecialFilters;
            return DefDatabase<SpecialThingFilterDef>.AllDefs.Where(sf =>
                sf.configurable && sf.parentCategory != null && !hidden.Contains(sf.defName) &&
                Items.Any(d => d.IsWithinCategory(sf.parentCategory)));
        }

        /// <summary>defNames of special filters the game hides in this kind's window.</summary>
        protected virtual HashSet<string> HiddenSpecialFilters => new HashSet<string>();

        /// <summary>Only apparel policies have hit point and quality limits in the game.</summary>
        public virtual bool HasHitPointsAndQuality => false;

        // ---- snapshots (for deleting and re-creating a policy on undo) -------------------------

        public abstract PolicySnapshot Snapshot(Policy policy);
        public abstract Policy Recreate(PolicySnapshot snapshot);

        protected static ThingFilter CopyOf(ThingFilter filter, ThingFilter into = null)
        {
            if (filter == null) return null;
            into ??= new ThingFilter();
            into.CopyAllowancesFrom(filter);
            return into;
        }

        public static string ItemLabel(ThingDef def) => PlainText.Plain(def.LabelCap);

        static Game Game => Current.Game ?? throw new McpToolException("No colony is loaded. Load a save or start a new game first.");

        // ======================================================================================

        sealed class ApparelKind : PolicyKind
        {
            public override string Key => "apparel";
            protected override string[] Aliases => new[] { "outfit", "outfits", "clothing", "clothes" };
            public override List<Policy> Policies() => Game.outfitDatabase.AllOutfits.Cast<Policy>().ToList();
            public override void Insert(Policy p, int i) => Game.outfitDatabase.AllOutfits.Insert(Math.Min(i, Game.outfitDatabase.AllOutfits.Count), (ApparelPolicy)p);
            public override void Remove(Policy p) => Game.outfitDatabase.AllOutfits.Remove((ApparelPolicy)p);
            public override Policy MakeNew() => Game.outfitDatabase.MakeNewOutfit();
            public override Policy Get(Pawn pawn) => pawn.outfits?.CurrentApparelPolicy;
            public override void Set(Pawn pawn, Policy p) => pawn.outfits.CurrentApparelPolicy = (ApparelPolicy)p;
            protected override IEnumerable<ThingDef> BuildItems() => ThingCategoryDefOf.Apparel.DescendantThingDefs;
            public override ThingFilter ItemFilter(Policy p) => ((ApparelPolicy)p).filter;
            protected override HashSet<string> HiddenSpecialFilters => new HashSet<string>
                { "AllowNonDeadmansApparel", "AllowVegetarian", "AllowCarnivore", "AllowCannibal", "AllowInsectMeat" };
            public override bool HasHitPointsAndQuality => true;

            public override PolicySnapshot Snapshot(Policy p) => new PolicySnapshot(this, p) { filter = CopyOf(((ApparelPolicy)p).filter) };

            public override Policy Recreate(PolicySnapshot s)
            {
                var p = new ApparelPolicy(s.id, s.label);
                CopyOf(s.filter, p.filter);
                return p;
            }
        }

        sealed class FoodKind : PolicyKind
        {
            public override string Key => "food";
            protected override string[] Aliases => new[] { "food restriction", "foods", "diet" };
            public override List<Policy> Policies() => Game.foodRestrictionDatabase.AllFoodRestrictions.Cast<Policy>().ToList();
            public override void Insert(Policy p, int i) => Game.foodRestrictionDatabase.AllFoodRestrictions.Insert(Math.Min(i, Game.foodRestrictionDatabase.AllFoodRestrictions.Count), (FoodPolicy)p);
            public override void Remove(Policy p) => Game.foodRestrictionDatabase.AllFoodRestrictions.Remove((FoodPolicy)p);
            public override Policy MakeNew() => Game.foodRestrictionDatabase.MakeNewFoodRestriction();
            public override Policy Get(Pawn pawn) => pawn.foodRestriction?.CurrentFoodPolicy;
            public override void Set(Pawn pawn, Policy p) => pawn.foodRestriction.CurrentFoodPolicy = (FoodPolicy)p;
            // The same rule the game's food policy window uses: anything with nutrition.
            protected override IEnumerable<ThingDef> BuildItems() =>
                DefDatabase<ThingDef>.AllDefs.Where(d => d.GetStatValueAbstract(StatDefOf.Nutrition) > 0f);
            public override ThingFilter ItemFilter(Policy p) => ((FoodPolicy)p).filter;
            protected override HashSet<string> HiddenSpecialFilters => new HashSet<string> { "AllowFresh" };

            public override PolicySnapshot Snapshot(Policy p) => new PolicySnapshot(this, p) { filter = CopyOf(((FoodPolicy)p).filter) };

            public override Policy Recreate(PolicySnapshot s)
            {
                var p = new FoodPolicy(s.id, s.label);
                CopyOf(s.filter, p.filter);
                return p;
            }
        }

        sealed class ReadingKind : PolicyKind
        {
            public override string Key => "reading";
            protected override string[] Aliases => new[] { "book", "books", "read" };
            public override List<Policy> Policies() => Game.readingPolicyDatabase.AllReadingPolicies.Cast<Policy>().ToList();
            public override void Insert(Policy p, int i) => Game.readingPolicyDatabase.AllReadingPolicies.Insert(Math.Min(i, Game.readingPolicyDatabase.AllReadingPolicies.Count), (ReadingPolicy)p);
            public override void Remove(Policy p) => Game.readingPolicyDatabase.AllReadingPolicies.Remove((ReadingPolicy)p);
            public override Policy MakeNew() => Game.readingPolicyDatabase.MakeNewReadingPolicy();
            public override Policy Get(Pawn pawn) => pawn.reading?.CurrentPolicy;
            public override void Set(Pawn pawn, Policy p) => pawn.reading.CurrentPolicy = (ReadingPolicy)p;
            protected override IEnumerable<ThingDef> BuildItems() => DefDatabase<ThingDef>.AllDefs.Where(d => d.HasComp<CompBook>());
            public override ThingFilter ItemFilter(Policy p) => ((ReadingPolicy)p).defFilter;

            // Reading policies keep book effects (skill books, research...) in a second filter.
            public override ThingFilter SpecialFilterTarget(Policy p) => ((ReadingPolicy)p).effectFilter;

            protected override IEnumerable<SpecialThingFilterDef> BuildSpecialFilters() =>
                DefDatabase<SpecialThingFilterDef>.AllDefs.Where(sf =>
                    sf.configurable && sf.parentCategory != null &&
                    (sf.parentCategory == ThingCategoryDefOf.BookEffects || sf.parentCategory.Parents.Contains(ThingCategoryDefOf.BookEffects)));

            public override PolicySnapshot Snapshot(Policy p)
            {
                var r = (ReadingPolicy)p;
                return new PolicySnapshot(this, p)
                {
                    filter = CopyOf(r.defFilter),
                    effectFilter = CopyOf(r.effectFilter, new ThingFilter(ThingCategoryDefOf.BookEffects, onlySpecialFilters: true)),
                };
            }

            public override Policy Recreate(PolicySnapshot s)
            {
                var p = new ReadingPolicy(s.id, s.label);
                CopyOf(s.filter, p.defFilter);
                if (s.effectFilter != null) CopyOf(s.effectFilter, p.effectFilter);
                return p;
            }
        }

        sealed class DrugKind : PolicyKind
        {
            public override string Key => "drug";
            protected override string[] Aliases => new[] { "drugs" };
            public override List<Policy> Policies() => Game.drugPolicyDatabase.AllPolicies.Cast<Policy>().ToList();
            public override void Insert(Policy p, int i) => Game.drugPolicyDatabase.AllPolicies.Insert(Math.Min(i, Game.drugPolicyDatabase.AllPolicies.Count), (DrugPolicy)p);
            public override void Remove(Policy p) => Game.drugPolicyDatabase.AllPolicies.Remove((DrugPolicy)p);
            public override Policy MakeNew() => Game.drugPolicyDatabase.MakeNewDrugPolicy();
            public override Policy Get(Pawn pawn) => pawn.drugs?.CurrentPolicy;
            public override void Set(Pawn pawn, Policy p) => pawn.drugs.CurrentPolicy = (DrugPolicy)p;
            // The same rule DrugPolicy uses to make its rows.
            protected override IEnumerable<ThingDef> BuildItems() =>
                DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.category == ThingCategory.Item && d.IsDrug);
            public override ThingFilter ItemFilter(Policy p) => null;
            public override ThingFilter SpecialFilterTarget(Policy p) => null;
            protected override IEnumerable<SpecialThingFilterDef> BuildSpecialFilters() => Enumerable.Empty<SpecialThingFilterDef>();

            public override bool Allows(Policy p, ThingDef item)
            {
                DrugPolicyEntry e = Entry((DrugPolicy)p, item);
                return e != null && (e.allowedForJoy || e.allowScheduled);
            }

            public static DrugPolicyEntry Entry(DrugPolicy policy, ThingDef drug)
            {
                for (int i = 0; i < policy.Count; i++)
                    if (policy[i].drug == drug) return policy[i];
                return null;
            }

            public override PolicySnapshot Snapshot(Policy p)
            {
                var d = (DrugPolicy)p;
                var entries = new List<DrugPolicyEntry>();
                for (int i = 0; i < d.Count; i++)
                {
                    var copy = new DrugPolicyEntry();
                    copy.CopyFrom(d[i]);
                    entries.Add(copy);
                }
                return new PolicySnapshot(this, p) { drugEntries = entries, drugSourceDef = d.sourceDef };
            }

            public override Policy Recreate(PolicySnapshot s)
            {
                var p = new DrugPolicy(s.id, s.label) { sourceDef = s.drugSourceDef };
                if (s.drugEntries != null)
                    foreach (DrugPolicyEntry saved in s.drugEntries)
                        Entry(p, saved.drug)?.CopyFrom(saved);
                return p;
            }
        }
    }

    /// <summary>
    /// A copy of a policy's settings, saved inside a change so the policy can be re-created after it is
    /// deleted (undo of a delete, or redo of a create). It copies the filters instead of keeping the
    /// policy object, because saving a second copy of a policy would clash with the real one on load.
    /// </summary>
    public class PolicySnapshot : IExposable
    {
        public string kind;
        public int id;
        public string label;
        public ThingFilter filter;
        public ThingFilter effectFilter;
        public List<DrugPolicyEntry> drugEntries;
        public DrugPolicyDef drugSourceDef;

        public PolicySnapshot() { } // for loading

        public PolicySnapshot(PolicyKind kind, Policy policy)
        {
            this.kind = kind.Key;
            id = policy.id;
            label = policy.label;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref kind, "kind");
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref label, "label");
            Scribe_Deep.Look(ref filter, "filter");
            Scribe_Deep.Look(ref effectFilter, "effectFilter");
            Scribe_Collections.Look(ref drugEntries, "drugEntries", LookMode.Deep);
            Scribe_Defs.Look(ref drugSourceDef, "drugSourceDef");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
                drugEntries?.RemoveAll(e => e == null || e.drug == null);
        }
    }
}
