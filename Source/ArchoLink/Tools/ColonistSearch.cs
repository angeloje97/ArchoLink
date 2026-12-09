using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using ArchoLink.Mcp;
using RimWorld;
using Verse;

namespace ArchoLink.Tools
{
    /// <summary>
    /// search_colonists (issue #2): find colonists by what they have, or don't have.
    /// Each criterion is a small test on a colonist (an age range, a trait, a skill level, a health
    /// condition...). The AI passes criteria in "have" (all must match) and "lack" (none may match).
    /// To add a criterion, add an entry to <see cref="Criteria"/> and to the schema text.
    /// </summary>
    public static class ColonistSearch
    {
        /// <summary>A named test. The value is the JSON the AI passed for it.</summary>
        sealed class Criterion
        {
            public string Description;
            public Func<Pawn, JsonNode, bool> Test;
        }

        static readonly Dictionary<string, Criterion> Criteria = new Dictionary<string, Criterion>(StringComparer.OrdinalIgnoreCase)
        {
            ["age"] = new Criterion
            {
                Description = "Biological age range in years: {\"min\": 18, \"max\": 40} (either end optional).",
                Test = (p, v) => InRange(p.ageTracker?.AgeBiologicalYears, v),
            },
            ["gender"] = new Criterion
            {
                Description = "\"Male\" or \"Female\".",
                Test = (p, v) => Same(p.gender.ToString(), Str(v)),
            },
            ["trait"] = new Criterion
            {
                Description = "A trait name, e.g. \"Tough\" or \"Pyromaniac\" (part of the label is enough).",
                Test = (p, v) => p.story?.traits?.allTraits.Any(t => Has(t.LabelCap, v) || Same(t.def.defName, Str(v))) == true,
            },
            ["skill"] = new Criterion
            {
                Description = "A skill at or above a level: {\"name\": \"Shooting\", \"min\": 8}. Add \"max\" for an upper bound.",
                Test = (p, v) => SkillOf(p, v) is SkillRecord s && !s.TotallyDisabled && InRange(s.Level, v),
            },
            ["passion"] = new Criterion
            {
                Description = "A skill they're passionate about: \"Cooking\", or {\"name\": \"Cooking\", \"level\": \"major\"}.",
                Test = (p, v) => SkillOf(p, v) is SkillRecord s && s.passion != Passion.None &&
                                 (!(v is JsonObject o) || o["level"] == null || Same(s.passion.ToString(), Str(o["level"]))),
            },
            ["incapable_of"] = new Criterion
            {
                Description = "A work type they can never do, e.g. \"Violent\", \"Firefighting\" or \"Cooking\".",
                Test = (p, v) => DefDatabase<WorkTypeDef>.AllDefsListForReading.Any(w => (Has(w.labelShort, v) || Same(w.defName, Str(v))) && p.WorkTypeIsDisabled(w))
                                 || p.story != null && p.CombinedDisabledWorkTags.ToString().IndexOf(Str(v), StringComparison.OrdinalIgnoreCase) >= 0,
            },
            ["condition"] = new Criterion
            {
                Description = "A health condition or implant (part of the name), e.g. \"bionic\", \"scar\", \"missing\", \"flu\", \"pregnant\". " +
                              "Use {\"name\": \"bionic\", \"part\": \"arm\"} to also match the body part.",
                Test = (p, v) => p.health?.hediffSet?.hediffs.Any(h => h.Visible &&
                                     Has(h.LabelCap, v is JsonObject o ? o["name"] : v) &&
                                     (!(v is JsonObject o2) || o2["part"] == null || Has(h.Part?.LabelCap ?? "whole body", o2["part"]))) == true,
            },
            ["missing_part"] = new Criterion
            {
                Description = "A body part they've lost, e.g. \"leg\", \"eye\", \"finger\".",
                Test = (p, v) => p.health?.hediffSet?.GetMissingPartsCommonAncestors().Any(m => Has(m.Part?.LabelCap, v)) == true,
            },
            ["mood"] = new Criterion
            {
                Description = "Mood range in percent: {\"min\": 0, \"max\": 35}.",
                Test = (p, v) => p.needs?.mood != null && InRange(p.needs.mood.CurLevelPercentage * 100f, v),
            },
            ["backstory"] = new Criterion
            {
                Description = "Text in their childhood or adulthood backstory title, e.g. \"soldier\".",
                Test = (p, v) => Has(p.story?.Childhood?.TitleCapFor(p.gender), v) || Has(p.story?.Adulthood?.TitleCapFor(p.gender), v),
            },
            ["xenotype"] = new Criterion
            {
                Description = "Xenotype name (Biotech), e.g. \"Baseliner\" or \"Hussar\".",
                Test = (p, v) => Has(p.genes?.XenotypeLabelCap ?? "Baseliner", v),
            },
            ["gene"] = new Criterion
            {
                Description = "A gene they carry (Biotech), part of the name, e.g. \"fire resistant\".",
                Test = (p, v) => p.genes?.GenesListForReading.Any(g => g.Active && Has(g.LabelCap, v)) == true,
            },
            ["ideoligion"] = new Criterion
            {
                Description = "Name of their ideoligion (Ideology).",
                Test = (p, v) => Has(p.Ideo?.name, v),
            },
            ["wearing"] = new Criterion
            {
                Description = "Apparel they're wearing, part of the name, e.g. \"flak\" or \"parka\".",
                Test = (p, v) => p.apparel?.WornApparel.Any(a => Has(a.LabelCap, v)) == true,
            },
            ["weapon"] = new Criterion
            {
                Description = "Their equipped weapon, part of the name, e.g. \"rifle\". Use \"any\" for armed at all.",
                Test = (p, v) => p.equipment?.Primary is ThingWithComps w && (Same(Str(v), "any") || Has(w.LabelCap, v)),
            },
            ["drafted"] = new Criterion
            {
                Description = "true to match drafted colonists.",
                Test = (p, v) => p.Drafted == Bool(v),
            },
            ["joined_how"] = new Criterion
            {
                Description = "How they joined (see get_colonist_info), e.g. \"starting colonist\", \"wanderer\", \"recruited prisoner\", \"born\", \"unknown\".",
                Test = (p, v) => Has(ArchoLinkGameComponent.Instance?.Joins?.For(p)?.Method, v),
            },
            ["joined_days_ago"] = new Criterion
            {
                Description = "When they joined, in days before now: {\"min\": 0, \"max\": 30} matches colonists who joined in the last 30 days.",
                Test = (p, v) => ArchoLinkGameComponent.Instance?.Joins?.For(p) is Colonists.JoinRecord j &&
                                 InRange((Find.TickManager.TicksGame - j.Tick) / (float)GenDate.TicksPerDay, v),
            },
        };

        public static void Register(McpServer server)
        {
            server.AddTool(new McpTool
            {
                Name = "search_colonists",
                Description =
                    "Find colonists by what they have or don't have. Put criteria in \"have\" (a colonist must match all of " +
                    "them) and/or \"lack\" (a colonist must match none of them). Each criterion is a key below; a value can " +
                    "also be a list, meaning every item must match (in have) or none may (in lack). Example: colonists aged " +
                    "18-40 who are Tough and not incapable of violence: {\"have\": {\"age\": {\"min\": 18, \"max\": 40}, " +
                    "\"trait\": \"Tough\"}, \"lack\": {\"incapable_of\": \"Violent\"}}. Text matching ignores case and " +
                    "matches part of a name. Criteria: " +
                    string.Join(" ", Criteria.Select(c => $"{c.Key}: {c.Value.Description}")),
                ReadOnly = true,
                InputSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["have"] = new JsonObject { ["type"] = "object", ["description"] = "Criteria every result must match." },
                        ["lack"] = new JsonObject { ["type"] = "object", ["description"] = "Criteria no result may match." },
                    },
                },
                Handler = args =>
                {
                    var have = ParseCriteria(args["have"], "have");
                    var lack = ParseCriteria(args["lack"], "lack");
                    if (have.Count == 0 && lack.Count == 0)
                        throw new McpToolException("Pass at least one criterion in have or lack. To list everyone, use list_colonists.");
                    return MainThread.Run(() => Search(have, lack));
                },
            });
        }

        /// <summary>Checks names and splits lists into one (criterion, value) pair per item. Runs off the main thread.</summary>
        static List<(string key, Criterion c, JsonNode value)> ParseCriteria(JsonNode node, string where)
        {
            var result = new List<(string, Criterion, JsonNode)>();
            if (node == null) return result;
            if (!(node is JsonObject obj))
                throw new McpToolException($"\"{where}\" must be an object of criteria, e.g. {{\"trait\": \"Tough\"}}.");
            foreach (var pair in obj)
            {
                if (!Criteria.TryGetValue(pair.Key, out Criterion c))
                    throw new McpToolException($"Unknown criterion '{pair.Key}' in {where}. Known: {string.Join(", ", Criteria.Keys)}.");
                if (pair.Value is JsonArray list)
                    foreach (JsonNode item in list) result.Add((pair.Key, c, item?.DeepClone()));
                else
                    result.Add((pair.Key, c, pair.Value?.DeepClone()));
            }
            return result;
        }

        static JsonNode Search(List<(string key, Criterion c, JsonNode value)> have, List<(string key, Criterion c, JsonNode value)> lack)
        {
            ArchoLinkGameComponent.Instance?.Joins?.Check(); // make sure recent joiners are known
            var results = new JsonArray();
            foreach (Pawn pawn in ColonyTools.Colonists())
            {
                if (have.All(h => Run(h.c, pawn, h.value)) && !lack.Any(l => Run(l.c, pawn, l.value)))
                {
                    results.Add(new JsonObject
                    {
                        ["id"] = pawn.ThingID,
                        ["name"] = ColonyTools.FullName(pawn),
                        ["shortName"] = PlainText.Plain(pawn.LabelShort),
                        ["age"] = pawn.ageTracker?.AgeBiologicalYears,
                    });
                }
            }
            return new JsonObject { ["count"] = results.Count, ["colonists"] = results };
        }

        static bool Run(Criterion c, Pawn pawn, JsonNode value)
        {
            try { return c.Test(pawn, value); }
            catch (Exception e) when (!(e is McpToolException)) { return false; } // e.g. a DLC feature missing on this pawn
        }

        // ---- helpers for reading the AI's values

        static string Str(JsonNode v)
        {
            if (v == null) return "";
            if (v is JsonValue jv && jv.TryGetValue(out string s)) return s.Trim();
            if (v is JsonObject o && o["name"] != null) return Str(o["name"]);
            return v.ToJsonString().Trim('"');
        }

        static bool Bool(JsonNode v) =>
            v is JsonValue jv && (jv.TryGetValue(out bool b) ? b : jv.TryGetValue(out string s) && bool.TryParse(s, out b) && b);

        static float? Num(JsonNode v)
        {
            if (v is JsonValue jv)
            {
                if (jv.TryGetValue(out double d)) return (float)d;
                if (jv.TryGetValue(out string s) && float.TryParse(s, out float f)) return f;
            }
            return null;
        }

        /// <summary>{"min": a, "max": b} (either optional), a bare number meaning exactly that, or for skills "min" only.</summary>
        static bool InRange(float? value, JsonNode v)
        {
            if (value == null) return false;
            if (v is JsonObject o)
            {
                float? min = Num(o["min"]), max = Num(o["max"]);
                if (min == null && max == null && o["name"] == null)
                    throw new McpToolException("A range needs \"min\" and/or \"max\", e.g. {\"min\": 18, \"max\": 40}.");
                return (min == null || value >= min) && (max == null || value <= max);
            }
            float? exact = Num(v);
            if (exact == null) throw new McpToolException($"Expected a number or a {{\"min\", \"max\"}} range, got {v?.ToJsonString()}.");
            return Math.Abs(value.Value - exact.Value) < 0.5f;
        }

        /// <summary>For skills: a bare skill name, or {"name"} with no bounds, just means "has the skill".</summary>
        static bool InRange(int value, JsonNode v) =>
            !(v is JsonObject o) || (o["min"] == null && o["max"] == null) || InRange((float?)value, v);

        static SkillRecord SkillOf(Pawn p, JsonNode v)
        {
            string name = Str(v);
            return p.skills?.skills.FirstOrDefault(s => Same(s.def.defName, name) || Same(PlainText.Plain(s.def.skillLabel), name));
        }

        static bool Has(string text, JsonNode v)
        {
            string wanted = Str(v);
            return !string.IsNullOrEmpty(wanted) && PlainText.Plain(text)?.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool Has(TaggedString text, JsonNode v) => Has(text.RawText, v);

        static bool Same(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
