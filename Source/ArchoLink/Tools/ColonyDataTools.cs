using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using ArchoLink.Mcp;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace ArchoLink.Tools
{
    /// <summary>
    /// Read-only colony data the Almanac's tips are checked against (issue #35, Section 2): the
    /// storyteller and difficulty, colony wealth by category, the map, resource counts, and live facts
    /// about any item or building from the game's own definitions (so they match the player's version,
    /// DLCs and mods). Every game read goes through MainThread.Run.
    /// </summary>
    public static class ColonyDataTools
    {
        public static void Register(McpServer server)
        {
            server.AddTool(new McpTool
            {
                Name = "get_colony_overview",
                Description =
                    "The settings and numbers behind most colony problems: storyteller and difficulty (threat scale, " +
                    "wealth-independent mode, permadeath, scenario), colony wealth by category (items, buildings, colonists " +
                    "and animals, floors) with the current raid points, and the map (biome, hilliness, outdoor temperature, " +
                    "days passed, colonist count). Wealth is in silver; raid points are what the storyteller spends on a raid now.",
                ReadOnly = true,
                InputSchema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
                Handler = _ => MainThread.Run(Overview),
            });

            server.AddTool(new McpTool
            {
                Name = "count_resources",
                Description =
                    "How much the colony has stored, from the game's resource counter (what the Resources list shows). " +
                    "Pass defNames (e.g. [\"Steel\", \"ComponentIndustrial\", \"MedicineIndustrial\"]) to count those, or " +
                    "leave it out for silver, total edible nutrition and the 30 largest stocks.",
                ReadOnly = true,
                InputSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["defNames"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["items"] = new JsonObject { ["type"] = "string" },
                            ["description"] = "Optional. Item defNames to count.",
                        },
                    },
                },
                Handler = args =>
                {
                    List<string> names = (args["defNames"] as JsonArray)?.Select(n => n?.ToString()).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
                    return MainThread.Run(() => CountResources(names));
                },
            });

            server.AddTool(new McpTool
            {
                Name = "get_def_info",
                Description =
                    "Live facts about an item, building, plant or animal from this game's own definitions: label, " +
                    "description, category, market value, base stats, build cost and research needed. Use it for the " +
                    "defs an Almanac tip names, or any defName, so numbers match the player's version, DLCs and mods.",
                ReadOnly = true,
                InputSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["defName"] = new JsonObject { ["type"] = "string", ["description"] = "A ThingDef defName, e.g. \"Gold\" or \"Turret_MiniTurret\"." },
                    },
                    ["required"] = new JsonArray("defName"),
                },
                Handler = args =>
                {
                    string defName = args["defName"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(defName))
                        throw new McpToolException("Pass a defName, e.g. \"Gold\".");
                    return MainThread.Run(() => DefInfo(defName.Trim()));
                },
            });
        }

        static Map HomeMap()
        {
            if (Current.ProgramState != ProgramState.Playing)
                throw new McpToolException("No colony is loaded. Load a save first.");
            Map map = Find.CurrentMap != null && Find.CurrentMap.IsPlayerHome ? Find.CurrentMap : Find.AnyPlayerHomeMap;
            if (map == null)
                throw new McpToolException("The player has no home map right now (e.g. only caravans).");
            return map;
        }

        static JsonNode Overview()
        {
            Map map = HomeMap();
            Storyteller teller = Find.Storyteller;
            Difficulty d = teller.difficulty;
            WealthWatcher wealth = map.wealthWatcher;
            return new JsonObject
            {
                ["storyteller"] = new JsonObject
                {
                    ["name"] = PlainText.Plain(teller.def.label),
                    ["difficulty"] = PlainText.Plain(teller.difficultyDef?.label ?? "custom"),
                    ["threatScale"] = Math.Round(d.threatScale, 2),
                    ["wealthIndependent"] = d.fixedWealthMode,
                    ["allowBigThreats"] = d.allowBigThreats,
                    ["permadeath"] = Find.GameInfo.permadeathMode,
                    ["scenario"] = PlainText.Plain(Find.Scenario?.name ?? ""),
                },
                ["wealth"] = new JsonObject
                {
                    ["total"] = Math.Round(wealth.WealthTotal),
                    ["items"] = Math.Round(wealth.WealthItems),
                    ["buildings"] = Math.Round(wealth.WealthBuildings),
                    ["colonistsAndAnimals"] = Math.Round(wealth.WealthPawns),
                    ["floorsOnly"] = Math.Round(wealth.WealthFloorsOnly),
                    ["raidPointsNow"] = Math.Round(StorytellerUtility.DefaultThreatPointsNow(map)),
                },
                ["map"] = new JsonObject
                {
                    ["biome"] = PlainText.Plain(map.Biome.label),
                    ["hilliness"] = HillinessUtility.GetLabel(map.TileInfo.hilliness),
                    ["outdoorTempC"] = Math.Round(map.mapTemperature.OutdoorTemp, 1),
                    ["daysPassed"] = GenDate.DaysPassed,
                    ["colonists"] = map.mapPawns.FreeColonistsCount,
                },
            };
        }

        static JsonNode CountResources(List<string> names)
        {
            Map map = HomeMap();
            ResourceCounter counter = map.resourceCounter;
            var counts = new JsonObject();
            if (names != null && names.Count > 0)
            {
                var unknown = new List<string>();
                foreach (string name in names)
                {
                    ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(name.Trim());
                    if (def == null) { unknown.Add(name); continue; }
                    counts[def.defName] = new JsonObject { ["label"] = PlainText.Plain(def.label), ["count"] = counter.GetCount(def) };
                }
                var result = new JsonObject { ["counts"] = counts };
                if (unknown.Count > 0)
                    result["unknownDefNames"] = new JsonArray(unknown.Select(u => (JsonNode)u).ToArray());
                return result;
            }
            foreach (KeyValuePair<ThingDef, int> pair in counter.AllCountedAmounts.Where(p => p.Value > 0).OrderByDescending(p => p.Value).Take(30))
                counts[pair.Key.defName] = new JsonObject { ["label"] = PlainText.Plain(pair.Key.label), ["count"] = pair.Value };
            return new JsonObject
            {
                ["silver"] = counter.Silver,
                ["edibleNutrition"] = Math.Round(counter.TotalHumanEdibleNutrition, 1),
                ["largestStocks"] = counts,
            };
        }

        static JsonNode DefInfo(string defName)
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (def == null)
            {
                List<string> close = DefDatabase<ThingDef>.AllDefsListForReading
                    .Where(t => t.defName.IndexOf(defName, StringComparison.OrdinalIgnoreCase) >= 0
                                || (t.label ?? "").IndexOf(defName, StringComparison.OrdinalIgnoreCase) >= 0)
                    .Select(t => t.defName).Take(10).ToList();
                throw new McpToolException(close.Count > 0
                    ? $"No ThingDef called '{defName}'. Close matches: {string.Join(", ", close)}."
                    : $"No ThingDef called '{defName}' in this game (its DLC or mod may not be loaded).");
            }

            var stats = new JsonObject();
            foreach (StatModifier mod in def.statBases ?? new List<StatModifier>())
            {
                if (mod?.stat == null) continue;
                float value;
                try { value = def.GetStatValueAbstract(mod.stat, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null); }
                catch (Exception) { value = mod.value; }
                stats[mod.stat.defName] = new JsonObject
                {
                    ["label"] = PlainText.Plain(mod.stat.label),
                    ["value"] = Math.Round(value, 2),
                    ["shown"] = PlainText.Plain(mod.stat.ValueToString(value)),
                };
            }

            var info = new JsonObject
            {
                ["defName"] = def.defName,
                ["label"] = PlainText.Plain(def.label),
                ["description"] = PlainText.Plain(def.description ?? ""),
                ["category"] = def.category.ToString(),
                ["marketValue"] = Math.Round(def.BaseMarketValue, 2),
                ["stats"] = stats,
                ["source"] = def.modContentPack?.Name ?? "unknown",
            };
            if (def.costList != null && def.costList.Count > 0)
                info["cost"] = new JsonArray(def.costList.Select(c => (JsonNode)new JsonObject { ["defName"] = c.thingDef.defName, ["count"] = c.count }).ToArray());
            if (def.MadeFromStuff)
                info["stuffCount"] = def.costStuffCount;
            if (def.researchPrerequisites != null && def.researchPrerequisites.Count > 0)
                info["research"] = new JsonArray(def.researchPrerequisites.Select(r => (JsonNode)PlainText.Plain(r.label)).ToArray());
            return info;
        }
    }
}
