using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using ArchoLink.Mcp;
using Verse;

namespace ArchoLink.Almanac
{
    /// <summary>
    /// The Almanac Module's MCP tools (issue #35): almanac_search and almanac_get. The tips live in
    /// Almanac/almanac.json inside the mod folder, so they ship with each release; only verified ones
    /// are used. The file is re-read when it changes on disk, so an edited file needs no game restart.
    /// </summary>
    public static class AlmanacTools
    {
        const string FileName = "almanac.json";

        static readonly object Gate = new object();
        static AlmanacIndex index;
        static string loadError;
        static DateTime loadedStamp;
        static string reportedError;

        /// <summary>
        /// Which tool reads each kind of live game data an entry's diagnose_with names (the part before
        /// the first dot). Kinds with no tool yet say so, so the assistant asks the player instead.
        /// </summary>
        static readonly Dictionary<string, string> CheckWith = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["storyteller"] = "get_colony_overview",
            ["wealth"] = "get_colony_overview",
            ["game"] = "get_colony_overview",
            ["map"] = "get_colony_overview",
            ["colonist"] = "list_colonists, then get_colonist_info (skills, gear, mood, needs, work)",
            ["colonists"] = "list_colonists, then get_colonist_info (skills, gear, mood, needs, work)",
            ["stock"] = "count_resources",
            ["defs"] = "get_def_info",
        };

        public static void Register(McpServer server)
        {
            server.AddTool(new McpTool
            {
                Name = "almanac_search",
                Description =
                    "Search the Almanac, ArchoLink's playbook of RimWorld tips, for the player's problem or question. " +
                    "Returns the best matches (id, title, category, short answer), best first. Then call almanac_get on " +
                    "the best one or two, check the live game data its diagnose_with lists, and answer with the fix that " +
                    "fits this colony. Rephrase the player's words into game terms if the first search misses.",
                ReadOnly = true,
                InputSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["query"] = new JsonObject { ["type"] = "string", ["description"] = "The question or problem, e.g. \"raids are too hard\"." },
                        ["category"] = new JsonObject { ["type"] = "string", ["description"] = "Optional. Only search this category (the result lists the categories)." },
                        ["limit"] = new JsonObject { ["type"] = "integer", ["description"] = "Optional. At most this many matches (default 5, max 20)." },
                    },
                    ["required"] = new JsonArray("query"),
                },
                Handler = args =>
                {
                    string query = args["query"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(query))
                        throw new McpToolException("Pass a query: the player's question or problem in a few words.");
                    string category = args["category"]?.GetValue<string>();
                    int limit = Math.Min(20, Math.Max(1, args["limit"]?.GetValue<int>() ?? 5));
                    AlmanacIndex almanac = Current();
                    var matches = new JsonArray();
                    foreach (AlmanacIndex.Hit hit in almanac.Search(query, category, limit))
                    {
                        matches.Add(new JsonObject
                        {
                            ["id"] = hit.Id,
                            ["title"] = hit.Title,
                            ["category"] = hit.Category,
                            ["answer"] = hit.Answer,
                        });
                    }
                    var result = new JsonObject
                    {
                        ["matches"] = matches,
                        ["categories"] = new JsonArray(almanac.Categories().Select(c => (JsonNode)c).ToArray()),
                    };
                    if (matches.Count == 0)
                        result["note"] = almanac.Count == 0
                            ? "The Almanac has no verified tips yet, so answer from your own knowledge and the live game data."
                            : "No tip matched. Try other words (game terms), drop the category, or answer from the live game data.";
                    return result;
                },
            });

            server.AddTool(new McpTool
            {
                Name = "almanac_get",
                Description =
                    "One Almanac tip in full: answer, steps, why, caveats, the game data to check before giving it " +
                    "(diagnose_with, with the tool that reads each), when it applies, the RimWorld defNames it's about " +
                    "(read their live stats with get_def_info), required DLC or research, game versions and related tips.",
                ReadOnly = true,
                InputSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["id"] = new JsonObject { ["type"] = "string", ["description"] = "The tip's id from almanac_search." },
                    },
                    ["required"] = new JsonArray("id"),
                },
                Handler = args =>
                {
                    string id = args["id"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(id))
                        throw new McpToolException("Pass the id of a tip from almanac_search.");
                    JsonObject entry = Current().Get(id);
                    if (entry == null)
                        throw new McpToolException($"No Almanac tip with id '{id}'. Use an id from almanac_search.");
                    if (entry["diagnose_with"] is JsonArray checks && checks.Count > 0)
                    {
                        var how = new JsonObject();
                        foreach (JsonNode node in checks)
                        {
                            string what = node?.ToString();
                            if (string.IsNullOrEmpty(what) || how.ContainsKey(what)) continue;
                            how[what] = ToolFor(what);
                        }
                        entry["check_with"] = how;
                    }
                    if (entry["defs"] is JsonArray defs && defs.Count > 0)
                        entry["defs_note"] = "Read each def's live stats with get_def_info; they match this player's version, DLCs and mods.";
                    entry.Remove("sources");
                    entry.Remove("review_notes");
                    return entry;
                },
            });
        }

        /// <summary>The tool that reads one diagnose_with item, e.g. "wealth.items" → get_colony_overview.</summary>
        internal static string ToolFor(string diagnoseWith)
        {
            string kind = diagnoseWith.Split('.')[0];
            return CheckWith.TryGetValue(kind, out string tool)
                ? tool
                : "no ArchoLink tool reads this yet: ask the player, or check it with a screenshot (take_screenshot)";
        }

        /// <summary>The Almanac file in this mod's folder.</summary>
        static string FilePath()
        {
            string root = ArchoLinkMod.Instance?.Content?.RootDir;
            return root == null ? null : Path.Combine(root, "Almanac", FileName);
        }

        /// <summary>
        /// The loaded Almanac, re-read when the file changes. A missing or broken file is logged once and
        /// makes the tools say the Almanac isn't available; the rest of the mod keeps working.
        /// </summary>
        static AlmanacIndex Current()
        {
            string path = FilePath();
            lock (Gate)
            {
                DateTime stamp = path != null && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                if (index == null && loadError == null || stamp != loadedStamp)
                {
                    loadedStamp = stamp;
                    try
                    {
                        if (stamp == DateTime.MinValue)
                            throw new FormatException($"{FileName} is missing from the mod's Almanac folder");
                        index = AlmanacIndex.Parse(File.ReadAllText(path));
                        loadError = null;
                        reportedError = null;
                    }
                    catch (Exception e) when (e is FormatException || e is IOException || e is UnauthorizedAccessException)
                    {
                        index = null;
                        loadError = e.Message;
                        if (reportedError != loadError)
                        {
                            reportedError = loadError;
                            Log.Error($"[ArchoLink] The Almanac isn't available: {loadError}. Its tools say so; the rest of the mod works.");
                        }
                    }
                }
                if (index == null)
                    throw new McpToolException($"The Almanac isn't available right now ({loadError}). Answer from your own knowledge and the live game data.");
                return index;
            }
        }
    }
}
