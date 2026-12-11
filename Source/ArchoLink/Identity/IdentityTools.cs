using System.Linq;
using System.Text.Json.Nodes;
using ArchoLink.Mcp;
using ArchoLink.Tools;
using Verse;

namespace ArchoLink.Identity
{
    /// <summary>
    /// The AI's memory tools (issue #48 Section 3): archolink_recall reads a few relevant memories,
    /// archolink_remember stores one. Memories are ArchoLink's own notes, not colony state, so they don't go
    /// through the change log (like notify_player); the player forgets or clears them in the memories window.
    /// </summary>
    public static class IdentityTools
    {
        public static void Register(McpServer server)
        {
            server.AddTool(new McpTool
            {
                Name = "archolink_recall",
                Description =
                    "Look up your ArchoLink memories for this colony (stored in this RimWorld save). query: a few keywords, " +
                    "such as a colonist's name, \"raid\" or \"goal\"; leave it out for the most important recent memories. " +
                    $"kind (optional): event, relationship, preference or goal. limit: default {IdentityRuntime.DefaultRecall}, " +
                    $"at most {IdentityRuntime.MaxRecall}. Recall only what the current question needs. A memory is what " +
                    "happened then, not what is true now: check current facts with the other tools. Says so when the " +
                    "player hasn't allowed the AI identity or has switched memory off.",
                ReadOnly = true,
                InputSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["query"] = new JsonObject { ["type"] = "string", ["description"] = "Keywords to match." },
                        ["kind"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(AiMemory.Kinds.Select(k => (JsonNode)k).ToArray()) },
                        ["limit"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = IdentityRuntime.MaxRecall },
                    },
                },
                Handler = args =>
                {
                    string query = args["query"]?.GetValue<string>();
                    string kind = Kind(args);
                    int limit = args["limit"]?.GetValue<int>() ?? IdentityRuntime.DefaultRecall;
                    return MainThread.Run(() =>
                    {
                        CheckActive();
                        var found = IdentityRuntime.Pick(IdentityRuntime.State, query, kind, limit);
                        return (JsonNode)new JsonObject
                        {
                            ["memories"] = new JsonArray(found.Select(m => (JsonNode)IdentityRuntime.ToJson(m)).ToArray()),
                            ["total_in_save"] = IdentityRuntime.State.memories.Count,
                            ["note"] = found.Count == 0
                                ? "No memory matches. Try fewer or different keywords, or leave the query out."
                                : "These are memories of past moments; check current facts with the other tools.",
                        };
                    });
                },
            });

            server.AddTool(new McpTool
            {
                Name = "archolink_remember",
                Description =
                    "Store a memory in this colony's save, for later sessions. Only for meaningful things: a relationship " +
                    "(\"The player trusts Mara with medicine\"), a preference (\"The player hates losing animals\") or a goal " +
                    "(\"Build a ship by year 3\"). Never for routine actions; ArchoLink records major events and new colonists " +
                    "by itself. kind: relationship, preference, goal or event. importance 1-3 (default 2). colonist " +
                    $"(optional) links it to a colonist. Text up to {IdentityRuntime.MaxTextLength} characters. The player " +
                    "can see and forget every memory. Not in the change log, since the colony doesn't change. Says so when " +
                    "the player hasn't allowed the AI identity or has switched memory off.",
                ReadOnly = false,
                InputSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["text"] = new JsonObject { ["type"] = "string", ["description"] = "The memory, in one or two plain sentences." },
                        ["kind"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(AiMemory.Kinds.Select(k => (JsonNode)k).ToArray()) },
                        ["importance"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 3 },
                        ["colonist"] = new JsonObject { ["type"] = "string", ["description"] = "Optional. A colonist's name or id." },
                    },
                    ["required"] = new JsonArray("text", "kind"),
                },
                Handler = args =>
                {
                    string text = PlainText.Plain(args["text"]?.GetValue<string>() ?? "").Trim();
                    if (string.IsNullOrEmpty(text)) throw new McpToolException("Pass the text to remember.");
                    if (text.Length > IdentityRuntime.MaxTextLength)
                        throw new McpToolException($"Keep a memory under {IdentityRuntime.MaxTextLength} characters; this one is {text.Length}.");
                    string kind = Kind(args) ?? throw new McpToolException("Pass kind: relationship, preference, goal or event.");
                    int importance = args["importance"]?.GetValue<int>() ?? 2;
                    if (importance < 1 || importance > 3) throw new McpToolException("importance must be 1, 2 or 3.");
                    string colonist = args["colonist"]?.GetValue<string>();
                    return MainThread.Run(() =>
                    {
                        CheckActive();
                        Pawn pawn = string.IsNullOrWhiteSpace(colonist) ? null : ColonyTools.FindColonist(colonist);
                        AiMemory m = IdentityRuntime.Record(kind, text, importance, pawn != null ? new[] { pawn.ThingID } : null, source: "ai");
                        if (m == null)
                            return (JsonNode)new JsonObject { ["stored"] = false, ["reason"] = "The same memory was already stored today." };
                        return (JsonNode)new JsonObject { ["stored"] = true, ["memory"] = IdentityRuntime.ToJson(m) };
                    });
                },
            });
        }

        static string Kind(JsonObject args)
        {
            string kind = args["kind"]?.GetValue<string>()?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(kind)) return null;
            if (!AiMemory.Kinds.Contains(kind))
                throw new McpToolException($"Unknown kind '{kind}'. Use event, relationship, preference or goal.");
            return kind;
        }

        /// <summary>Throws a message the AI can act on when memories can't be used. Main thread.</summary>
        static void CheckActive()
        {
            IdentityState state = IdentityRuntime.State;
            if (state == null) throw new McpToolException("No colony is loaded. Memories belong to a save; ask the player to load one.");
            if (state.consent != IdentityConsent.Allowed)
                throw new McpToolException("The player hasn't allowed ArchoLink's AI identity for this colony, so there are no " +
                                           "memories. Don't ask about it repeatedly; they can change it in ArchoLink's mod settings.");
            if (state.memoryOff)
                throw new McpToolException("The player switched ArchoLink memory off for this colony. Don't record or look up memories.");
        }
    }
}
