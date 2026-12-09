using System;
using System.Text.Json.Nodes;
using ArchoLink.Mcp;
using ArchoLink.Notifications;
using Verse;

namespace ArchoLink.Tools
{
    /// <summary>
    /// notify_player: lets the AI send the player an in-game message or letter on purpose (issue #10).
    /// Notifications aren't colony state, so they don't go through the change log.
    /// </summary>
    public static class NotifyTool
    {
        public static void Register(McpServer server)
        {
            server.AddTool(new McpTool
            {
                Name = "notify_player",
                Description =
                    "Show the player a notification inside RimWorld, without changing anything in the colony. " +
                    "style \"message\" (default) is a short line in the top-left corner that fades after a few seconds; " +
                    "\"letter\" is an envelope icon on the right edge the player clicks to read (use a title and a longer " +
                    "text; good for things they shouldn't miss). tone: neutral (default), positive, negative or warning. " +
                    "colonist (optional) links it to a colonist so the player can jump to them. Everything shows with an " +
                    "\"ArchoLink:\" prefix. Works only while the player allows it in the ArchoLink mod settings; " +
                    "otherwise it says so. Not logged in the change log, since nothing in the colony changes.",
                ReadOnly = false,
                InputSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["text"] = new JsonObject { ["type"] = "string", ["description"] = "What to tell the player." },
                        ["style"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("message", "letter") },
                        ["title"] = new JsonObject { ["type"] = "string", ["description"] = "Letter title. Defaults to the start of the text." },
                        ["tone"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("neutral", "positive", "negative", "warning") },
                        ["colonist"] = new JsonObject { ["type"] = "string", ["description"] = "Optional. A colonist's name or id to link to." },
                    },
                    ["required"] = new JsonArray("text"),
                },
                Handler = args =>
                {
                    if (!Notify.DirectEnabled)
                        throw new McpToolException("In-game notifications from the AI are turned off. The player can turn on " +
                                                   "\"Let the AI send me messages\" in the ArchoLink mod settings.");

                    string text = args["text"]?.GetValue<string>()?.Trim();
                    if (string.IsNullOrEmpty(text)) throw new McpToolException("Pass the text to show.");
                    string style = args["style"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? "message";
                    if (style != "message" && style != "letter") throw new McpToolException("style must be \"message\" or \"letter\".");
                    string title = args["title"]?.GetValue<string>()?.Trim();
                    string colonist = args["colonist"]?.GetValue<string>();
                    Tone tone = (args["tone"]?.GetValue<string>()?.Trim().ToLowerInvariant()) switch
                    {
                        null or "" or "neutral" => Tone.Neutral,
                        "positive" => Tone.Positive,
                        "negative" => Tone.Negative,
                        "warning" => Tone.Warning,
                        string other => throw new McpToolException($"Unknown tone '{other}'. Use neutral, positive, negative or warning."),
                    };

                    return MainThread.Run(() =>
                    {
                        Pawn pawn = string.IsNullOrWhiteSpace(colonist) ? null : ColonyTools.FindColonist(colonist);
                        if (style == "letter")
                        {
                            if (string.IsNullOrEmpty(title)) title = text.Length <= 40 ? text : text.Substring(0, 37) + "...";
                            Notify.Letter(title, text, tone, pawn != null ? new Thing[] { pawn } : null);
                        }
                        else
                        {
                            Notify.Message(text, tone, pawn);
                        }
                        return (JsonNode)new JsonObject { ["shown"] = style, ["text"] = Notify.Prefix + text };
                    });
                },
            });
        }
    }
}
