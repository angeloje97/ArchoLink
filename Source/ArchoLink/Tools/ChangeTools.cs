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
                    "undoes the most recent action that is still applied. If the action has child actions (for example " +
                    "item edits to a policy the action created), those are undone first, all as one step. The undo is " +
                    "itself logged and refers to the action it undid. If the game changed since (for example the player " +
                    "edited the same setting), it refuses and lists the differences; pass force=true to undo anyway.",
                ReadOnly = false,
                InputSchema = UndoRedoSchema("The id of the action to undo, from get_change_log. Leave out for the latest."),
                Handler = args => Run(args, (log, id, force) => log.Undo(id, force, "undo", "AI")),
            });

            server.AddTool(new McpTool
            {
                Name = "redo",
                Description =
                    "Apply an undone action again. With no actionId it redoes the action undone most recently. " +
                    "mode chooses what comes back with it: \"only\" (just this action; not allowed while its parent is " +
                    "undone), \"with_parent\" (its undone parent first, then this action), or \"group\" (the top parent " +
                    "and every undone action under it). Default: with_parent if the parent is undone, otherwise only. " +
                    "If the game changed since the undo, it refuses and lists the differences; pass force=true to redo anyway.",
                ReadOnly = false,
                InputSchema = RedoSchema(),
                Handler = args =>
                {
                    RedoMode? mode = ParseMode(args["mode"]?.GetValue<string>());
                    return Run(args, (log, id, force) => log.Redo(id, mode, force, "redo", "AI"));
                },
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
                            entries.Add(WithChildren(log, r.ToJson(includeChanges), r));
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
                    ["action"] = log.Find(entry.RefId) is ChangeRecord a ? WithChildren(log, a.ToJson(includeChanges: true), a) : null,
                };
            });
        }

        static JsonObject WithChildren(ChangeLog log, JsonObject json, ChangeRecord r)
        {
            if (r.Kind != ChangeKind.Action) return json;
            var children = log.Children(r);
            if (children.Count > 0)
                json["children"] = new JsonArray(children.Select(c => (JsonNode)c.Id).ToArray());
            return json;
        }

        static RedoMode? ParseMode(string mode)
        {
            switch (mode?.Trim().ToLowerInvariant())
            {
                case null: case "": return null;
                case "only": return RedoMode.Only;
                case "with_parent": return RedoMode.WithParent;
                case "group": return RedoMode.Group;
                default: throw new McpToolException($"Unknown mode '{mode}'. Use only, with_parent or group.");
            }
        }

        static JsonObject RedoSchema()
        {
            JsonObject schema = UndoRedoSchema("The id of the undone action to redo, from get_change_log. Leave out for the latest.");
            ((JsonObject)schema["properties"])["mode"] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray("only", "with_parent", "group"),
                ["description"] = "What to redo along with the action. See the tool description.",
            };
            return schema;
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
