using System;
using System.Linq;
using System.Text.Json.Nodes;
using ArchoLink.Changes;
using ArchoLink.Mcp;

namespace ArchoLink.Tools
{
    /// <summary>undo, redo and get_change_log: the AI's view of the change log (see Changes/ChangeLog.cs).</summary>
    public static class ChangeTools
    {
        public static void Register(McpServer server)
        {
            server.AddTool(new McpTool
            {
                Name = "undo",
                Description =
                    "Undo a change made through ArchoLink, restoring the values from before it. With no actionId it " +
                    "undoes the most recent action that is still applied. The undo is itself logged and refers to " +
                    "the action it undid. If the game changed since (for example the player edited the same " +
                    "setting), it refuses and lists the differences; pass force=true to undo anyway.",
                ReadOnly = false,
                InputSchema = UndoRedoSchema("The id of the action to undo, from get_change_log. Leave out for the latest."),
                Handler = args => Run(args, (log, id, force) => log.Undo(id, force, "undo", "AI")),
            });

            server.AddTool(new McpTool
            {
                Name = "redo",
                Description =
                    "Apply an undone action again. With no actionId it redoes the action undone most recently. " +
                    "If the game changed since the undo, it refuses and lists the differences; pass force=true to redo anyway.",
                ReadOnly = false,
                InputSchema = UndoRedoSchema("The id of the undone action to redo, from get_change_log. Leave out for the latest."),
                Handler = args => Run(args, (log, id, force) => log.Redo(id, force, "redo", "AI")),
            });

            server.AddTool(new McpTool
            {
                Name = "get_change_log",
                Description =
                    "Read the history of changes made through ArchoLink in this colony, newest first. Entries are " +
                    "actions (kind \"action\", with status applied or undone and the individual changes: what, " +
                    "before, after) and undo/redo entries (kind \"undo\"/\"redo\", whose refersTo is the action's id). " +
                    "Use the ids with undo and redo.",
                ReadOnly = true,
                InputSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["limit"] = new JsonObject
                        {
                            ["type"] = "integer",
                            ["description"] = "How many entries to return, newest first. Default 20.",
                        },
                        ["includeChanges"] = new JsonObject
                        {
                            ["type"] = "boolean",
                            ["description"] = "Include each action's individual changes. Default true.",
                        },
                    },
                },
                Handler = args =>
                {
                    int limit = Math.Clamp(args["limit"]?.GetValue<int>() ?? 20, 1, ChangeLog.MaxRecords);
                    bool includeChanges = args["includeChanges"]?.GetValue<bool>() ?? true;
                    return MainThread.Run(() =>
                    {
                        ChangeLog log = ChangeLog.Require();
                        var entries = new JsonArray();
                        foreach (ChangeRecord r in log.Records.Reverse().Take(limit))
                            entries.Add(r.ToJson(includeChanges));
                        return (JsonNode)new JsonObject { ["total"] = log.Records.Count, ["entries"] = entries };
                    });
                },
            });
        }

        static JsonNode Run(JsonObject args, Func<ChangeLog, int?, bool, ChangeRecord> action)
        {
            int? id = args["actionId"]?.GetValue<int>();
            bool force = args["force"]?.GetValue<bool>() ?? false;
            return MainThread.Run(() =>
            {
                ChangeLog log = ChangeLog.Require();
                ChangeRecord entry = action(log, id, force);
                return (JsonNode)new JsonObject
                {
                    ["entry"] = entry.ToJson(includeChanges: false),
                    ["action"] = log.Find(entry.RefId)?.ToJson(includeChanges: true),
                };
            });
        }

        static JsonObject UndoRedoSchema(string idDescription) => new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["actionId"] = new JsonObject { ["type"] = "integer", ["description"] = idDescription },
                ["force"] = new JsonObject
                {
                    ["type"] = "boolean",
                    ["description"] = "Overwrite values that changed since. Only after the player agrees. Default false.",
                },
            },
        };
    }
}
