using System.Text.Json.Nodes;
using ArchoLink.Mcp;

namespace ArchoLink.Personas
{
    /// <summary>The archolink_boot tool (issue #45): how the AI learns who it is on save load.</summary>
    public static class PersonaTools
    {
        public static void Register(McpServer server)
        {
            server.AddTool(new McpTool
            {
                Name = "archolink_boot",
                Description =
                    "Call this first in every session, and again whenever the persona line at the top of a tool result " +
                    "changes. Returns who you are in this colony: the active ArchoLink persona's briefing, its current " +
                    "stage, the player's content level, the rule that facts never change with the persona, example lines " +
                    "and a short colony summary. At the main menu it returns a neutral offline voice. The player decides " +
                    "in the game whether these behavior instructions are sent; until they do, it returns a neutral voice " +
                    "and a later tool result tells you to call it again.",
                ReadOnly = true,
                InputSchema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
                // The permission gate runs here, on the server thread, after the game thread built the answer (#49).
                Handler = _ => Identity.PromptPermission.Gate(MainThread.Run(PersonaRuntime.Boot, requireColony: false)),
            });
        }
    }
}
