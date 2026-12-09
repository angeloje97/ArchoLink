using System;
using System.Collections.Generic;
using System.Linq;
using ArchoLink.Mcp;
using RimWorld;
using Verse;

namespace ArchoLink.Tools.Policies
{
    /// <summary>
    /// Turns names the AI typed ("duster", "Fine meal", "Headgear") into the game's item definitions.
    /// In RimWorld every kind of item is a ThingDef with a defName (internal id such as "Apparel_Duster")
    /// and a label (display name such as "duster"). Both are matched, ignoring case.
    /// </summary>
    public static class ItemLookup
    {
        /// <summary>
        /// Finds one item among <paramref name="items"/>. defName first, then the label. If two items share
        /// a label (mods do this), it refuses and lists their defNames so the AI can pick one.
        /// </summary>
        public static ThingDef FindItem(string name, IReadOnlyCollection<ThingDef> items, string whatList)
        {
            ThingDef def = TryFindItem(name, items, out string error);
            return def ?? throw new McpToolException(error ?? NotFound(name, items, whatList));
        }

        /// <summary>Finds an explicitly named item, returning null when the name is a category or wildcard.</summary>
        public static ThingDef FindExplicitItem(string name, IReadOnlyCollection<ThingDef> items)
        {
            string wanted = name.Trim();
            if (wanted == "*" || Same(wanted, "all")) return null;

            ThingDef def = TryFindItem(name, items, out string error);
            if (error != null) throw new McpToolException(error);
            return def;
        }

        /// <summary>Null and no error: not found. Null with error: ambiguous.</summary>
        static ThingDef TryFindItem(string name, IReadOnlyCollection<ThingDef> items, out string error)
        {
            error = null;
            string wanted = name.Trim();

            List<ThingDef> matches = items.Where(d => Same(d.defName, wanted)).ToList();
            if (matches.Count == 0)
                matches = items.Where(d => Same(PlainText.Plain(d.label), wanted) || Same(PolicyKind.ItemLabel(d), wanted)).ToList();

            if (matches.Count == 1) return matches[0];
            if (matches.Count > 1)
                error = $"'{name}' fits more than one item: {string.Join(", ", matches.Select(Describe))}. Use the defName.";
            return null;
        }

        /// <summary>
        /// For allow/disallow lists: an item name, or a category name ("Headgear", "Meals") which stands for
        /// every item of this policy kind inside that category.
        /// </summary>
        public static List<ThingDef> FindItemsOrCategory(string name, PolicyKind kind)
        {
            ThingDef def = TryFindItem(name, kind.Items, out string error);
            if (def != null) return new List<ThingDef> { def };
            if (error != null) throw new McpToolException(error);

            string wanted = name.Trim();
            ThingCategoryDef cat =
                DefDatabase<ThingCategoryDef>.AllDefs.FirstOrDefault(c => Same(c.defName, wanted)) ??
                DefDatabase<ThingCategoryDef>.AllDefs.FirstOrDefault(c => Same(PlainText.Plain(c.label), wanted));
            if (cat != null)
            {
                List<ThingDef> inCat = cat.DescendantThingDefs.Intersect(kind.Items).ToList();
                if (inCat.Count > 0) return inCat;
                throw new McpToolException($"The category '{PlainText.Plain(cat.LabelCap)}' has no items a {kind.Key} policy can allow.");
            }

            throw new McpToolException(NotFound(name, kind.Items, $"{kind.Key} policy items or categories"));
        }

        public static string Describe(ThingDef d) => $"{PolicyKind.ItemLabel(d)} ({d.defName})";

        static string NotFound(string name, IEnumerable<ThingDef> items, string whatList)
        {
            string wanted = name.Trim();
            List<string> close = items
                .Where(d => Contains(d.label, wanted) || Contains(d.defName, wanted))
                .Take(10).Select(Describe).ToList();
            return close.Count > 0
                ? $"No item called '{name}' among {whatList}. Did you mean: {string.Join(", ", close)}?"
                : $"No item called '{name}' among {whatList}.";
        }

        static bool Contains(string text, string part) =>
            text != null && text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        static bool Same(string a, string b) =>
            !string.IsNullOrEmpty(a) && string.Equals(a.Trim(), b, StringComparison.OrdinalIgnoreCase);

        /// <summary>A special filter ("Allow rotten", a book effect) by label or defName.</summary>
        public static SpecialThingFilterDef FindSpecialFilter(string name, PolicyKind kind)
        {
            string wanted = name.Trim();
            List<SpecialThingFilterDef> all = kind.SpecialFilters;
            if (all.Count == 0)
                throw new McpToolException($"{kind.Title} policies have no special filters.");
            List<SpecialThingFilterDef> matches = all.Where(f => Same(f.defName, wanted)).ToList();
            if (matches.Count == 0)
                matches = all.Where(f => Same(PlainText.Plain(f.label), wanted) || Same(PlainText.Plain(f.LabelCap), wanted)).ToList();
            if (matches.Count == 1) return matches[0];
            string list = string.Join(", ", all.Select(f => $"{PlainText.Plain(f.LabelCap)} ({f.defName})"));
            if (matches.Count > 1)
                throw new McpToolException($"'{name}' fits more than one special filter. Use the defName: {list}.");
            throw new McpToolException($"No {kind.Key} policy special filter called '{name}'. They are: {list}.");
        }
    }
}
