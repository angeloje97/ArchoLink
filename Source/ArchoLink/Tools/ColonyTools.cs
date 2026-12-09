using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using ArchoLink.Mcp;
using RimWorld;
using Verse;

namespace ArchoLink.Tools
{
    /// <summary>Read-only tools that describe the colony. Every game read goes through MainThread.Run.</summary>
    public static class ColonyTools
    {
        public static void Register(McpServer server)
        {
            server.AddTool(new McpTool
            {
                Name = "list_colonists",
                Description = "List the free colonists in the current colony, with their id and what each one is doing right now.",
                ReadOnly = true,
                InputSchema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
                Handler = _ => MainThread.Run(ListColonists),
            });

            server.AddTool(new McpTool
            {
                Name = "get_colonist_info",
                Description =
                    "Detailed information about one colonist: when and how they joined (joined: date, method such as " +
                    "\"starting colonist\", \"wanderer joined\", \"recruited prisoner\", \"born in colony\" or \"unknown\", " +
                    "source letter or quest, and estimated=true when worked out after the fact), backstory, traits, skills with passions, mood with the " +
                    "thoughts behind it and mental break thresholds, needs, health conditions and capacities, gear, " +
                    "and assigned apparel/food/drug policies. Percentages are 0-100.",
                ReadOnly = true,
                InputSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["colonist"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["description"] = "The colonist's name or id from list_colonists.",
                        },
                    },
                    ["required"] = new JsonArray("colonist"),
                },
                Handler = args =>
                {
                    string colonist = args["colonist"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(colonist))
                        throw new McpToolException("Pass a colonist name or id. Call list_colonists to see them.");
                    return MainThread.Run(() => ColonistInfo.Describe(FindColonist(colonist)));
                },
            });

            server.AddTool(new McpTool
            {
                Name = "get_work_priorities",
                Description =
                    "Read the Work tab. For each colonist, gives the priority of every work type: 1 is highest, 4 is lowest, " +
                    "0 means not assigned, and \"disabled\" means the colonist can never do it (backstory, traits or health). " +
                    "If useWorkPriorities is false the game ignores the numbers and only treats non-zero as on.",
                ReadOnly = true,
                InputSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["colonist"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["description"] = "Optional. A colonist's name or id from list_colonists. Leave out to get everyone.",
                        },
                    },
                },
                Handler = args =>
                {
                    string colonist = args["colonist"]?.GetValue<string>();
                    return MainThread.Run(() => GetWorkPriorities(colonist));
                },
            });
        }

        static JsonNode ListColonists()
        {
            var list = new JsonArray();
            foreach (Pawn pawn in Colonists())
            {
                list.Add(new JsonObject
                {
                    ["id"] = pawn.ThingID,
                    ["name"] = FullName(pawn),
                    ["shortName"] = PlainText.Plain(pawn.LabelShort),
                    ["drafted"] = pawn.Drafted,
                    ["currentActivity"] = PlainText.Activity(pawn),
                });
            }
            return list;
        }

        static JsonNode GetWorkPriorities(string colonistFilter)
        {
            // Same order as the columns in the Work tab.
            List<WorkTypeDef> workTypes = DefDatabase<WorkTypeDef>.AllDefsListForReading
                .Where(w => w.visible)
                .OrderByDescending(w => w.naturalPriority)
                .ToList();

            IEnumerable<Pawn> pawns = colonistFilter == null ? Colonists() : new[] { FindColonist(colonistFilter) };

            var colonists = new JsonArray();
            foreach (Pawn pawn in pawns)
            {
                if (pawn.workSettings == null || !pawn.workSettings.EverWork) continue;

                var priorities = new JsonObject();
                foreach (WorkTypeDef work in workTypes)
                {
                    priorities[work.defName] = pawn.WorkTypeIsDisabled(work)
                        ? (JsonNode)"disabled"
                        : pawn.workSettings.GetPriority(work);
                }

                colonists.Add(new JsonObject
                {
                    ["id"] = pawn.ThingID,
                    ["name"] = FullName(pawn),
                    ["shortName"] = PlainText.Plain(pawn.LabelShort),
                    ["priorities"] = priorities,
                });
            }

            var workTypeList = new JsonArray();
            foreach (WorkTypeDef work in workTypes)
                workTypeList.Add(new JsonObject { ["defName"] = work.defName, ["label"] = PlainText.Plain(work.labelShort) });

            return new JsonObject
            {
                ["useWorkPriorities"] = Find.PlaySettings.useWorkPriorities,
                ["workTypes"] = workTypeList,
                ["colonists"] = colonists,
            };
        }

        internal static IEnumerable<Pawn> Colonists() => PawnsFinder.AllMaps_FreeColonists;

        public static string FullName(Pawn pawn) => PlainText.Plain(pawn.Name?.ToStringFull ?? pawn.LabelShort);

        /// <summary>"James Scotti (Human607364)": a label that is never ambiguous, for error messages.</summary>
        internal static string Describe(Pawn pawn) => $"{FullName(pawn)} ({pawn.ThingID})";

        /// <summary>
        /// Finds one colonist by id, full name, short name/nickname, first name or last name (case is ignored).
        /// If the text fits more than one colonist (two "Scotti"s), it refuses and lists them, so a
        /// tool never acts on the wrong pawn.
        /// </summary>
        internal static Pawn FindColonist(string nameOrId)
        {
            string wanted = nameOrId.Trim();
            List<Pawn> all = Colonists().ToList();

            Pawn byId = all.FirstOrDefault(p => Same(p.ThingID, wanted));
            if (byId != null) return byId;

            // Try the most specific kind of name first: full name, then the short name the game shows
            // (usually the nickname, e.g. "Toy"), then any first or last name. The first kind that
            // matches anyone decides, so "Toy" means Rush 'Toy' even though Raynard's surname is Toy.
            List<Pawn> matches = all.Where(p => Same(FullName(p), wanted)).ToList();
            if (matches.Count == 0)
                matches = all.Where(p => Same(PlainText.Plain(p.LabelShort), wanted)).ToList();
            if (matches.Count == 0)
                matches = all.Where(p => NameParts(p).Any(part => Same(part, wanted))).ToList();

            if (matches.Count == 1) return matches[0];

            if (matches.Count > 1)
                throw new McpToolException(
                    $"'{nameOrId}' fits more than one colonist: {string.Join(", ", matches.Select(Describe))}. " +
                    "Use the full name or the id.");

            throw new McpToolException(
                $"No colonist called '{nameOrId}'. Colonists: {string.Join(", ", all.Select(Describe))}");
        }

        static IEnumerable<string> NameParts(Pawn pawn)
        {
            if (pawn.Name is NameTriple triple)
            {
                yield return triple.First;
                yield return triple.Nick;
                yield return triple.Last;
            }
        }

        static bool Same(string a, string b) =>
            !string.IsNullOrEmpty(a) && string.Equals(a.Trim(), b, StringComparison.OrdinalIgnoreCase);
    }
}
