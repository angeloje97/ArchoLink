using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using ArchoLink.Mcp;
using Verse;

namespace ArchoLink.Events
{
    /// <summary>One major game event, as sent to MCP clients and kept in the recent-events history.</summary>
    public sealed class GameEvent
    {
        /// <summary>
        /// Increases with every event and across RimWorld restarts (it starts from the real time in
        /// milliseconds times 1000), so a client can always ask for events "since" the last id it saw.
        /// </summary>
        public long Id;
        /// <summary>threat, condition_started, condition_ended, colonist_downed or colonist_killed.</summary>
        public string Type;
        /// <summary>major or minor.</summary>
        public string Severity;
        public string Summary;
        public string GameDate;
        public DateTime TimeUtc;
        /// <summary>Short machine-readable detail, e.g. the game condition's def name ("SolarFlare").</summary>
        public string Detail;
        public string Map;
        public List<(string id, string name)> Pawns = new List<(string, string)>();

        public JsonObject ToJson()
        {
            var json = new JsonObject
            {
                ["id"] = Id,
                ["type"] = Type,
                ["severity"] = Severity,
                ["summary"] = Summary,
                ["gameDate"] = GameDate,
                ["time"] = TimeUtc.ToString("o"),
            };
            if (!string.IsNullOrEmpty(Detail)) json["detail"] = Detail;
            if (!string.IsNullOrEmpty(Map)) json["map"] = Map;
            if (Pawns.Count > 0)
                json["pawns"] = new JsonArray(Pawns.Select(p => (JsonNode)new JsonObject { ["id"] = p.id, ["name"] = p.name }).ToArray());
            return json;
        }
    }

    /// <summary>
    /// The major-event feed (issue #32). EventDetector finds events on the main thread and calls Publish,
    /// which keeps them in a bounded in-memory history and queues a notifications/archolink/event message
    /// for every connected MCP client. Sending happens on the server's own thread, so a slow or dead client
    /// never stalls the game. The history is never saved into the colony save.
    ///
    /// get_recent_events lets a client that was disconnected catch up with what it missed.
    /// </summary>
    public static class EventFeed
    {
        public const string NotificationMethod = "notifications/archolink/event";
        public const int DefaultHistorySize = 100;

        static readonly object historyLock = new object();
        static readonly LinkedList<GameEvent> history = new LinkedList<GameEvent>();
        static long nextId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000;

        public static readonly string[] Types = { "threat", "condition_started", "condition_ended", "colonist_downed", "colonist_killed" };

        public static bool Enabled => ArchoLinkMod.Settings?.eventFeed ?? true;

        /// <summary>The detector runs when the feed is on or the AI's memory needs events (issue #48).</summary>
        public static bool DetectorNeeded => Enabled || Identity.IdentityRuntime.MemoryActive;

        static int HistorySize => Math.Max(1, ArchoLinkMod.Settings?.eventHistorySize ?? DefaultHistorySize);

        /// <summary>
        /// Records an event and queues it for connected clients (when the feed is on), and gives it to the AI's
        /// memory (#48). Main thread. Never throws.
        /// </summary>
        public static void Publish(GameEvent e)
        {
            try { Identity.IdentityRuntime.RecordEvent(e); }
            catch (Exception ex) { Log.WarningOnce($"[ArchoLink] Could not record a memory: {ex.Message}", 0x5E7F); }
            if (!Enabled) return;
            try
            {
                lock (historyLock)
                {
                    e.Id = ++nextId;
                    history.AddLast(e);
                    while (history.Count > HistorySize) history.RemoveFirst();
                }
                ArchoLinkStartup.Server?.QueueNotification(NotificationMethod, e.ToJson());
            }
            catch (Exception ex)
            {
                Log.WarningOnce($"[ArchoLink] Could not publish a game event: {ex.Message}", 0x5E7E);
            }
        }

        /// <summary>Events after sinceId (all kept events if null), oldest first, at most limit of the newest.</summary>
        public static List<GameEvent> Recent(long? sinceId, ICollection<string> types, int limit)
        {
            lock (historyLock)
            {
                var matches = history
                    .Where(e => sinceId == null || e.Id > sinceId.Value)
                    .Where(e => types == null || types.Count == 0 || types.Contains(e.Type))
                    .ToList();
                return matches.Skip(Math.Max(0, matches.Count - limit)).ToList();
            }
        }

        public static long? NewestId
        {
            get { lock (historyLock) return history.Last?.Value.Id; }
        }

        public static void Register(McpServer server)
        {
            server.AddTool(new McpTool
            {
                Name = "get_recent_events",
                Description =
                    "Major game events ArchoLink noticed recently (raids and other threats, game conditions such as a solar " +
                    "flare starting or ending, colonists downed or killed), oldest first. Connected clients also get each one " +
                    $"live as a {NotificationMethod} notification on the event stream; use this tool to catch up after a " +
                    "disconnect by passing the last id you saw as since_id. Only the last events of this RimWorld session " +
                    "are kept (not saved with the colony). Event ids keep increasing across RimWorld restarts.",
                ReadOnly = true,
                InputSchema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["since_id"] = new JsonObject { ["type"] = "integer", ["description"] = "Only events with a higher id than this." },
                        ["types"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["items"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(Types.Select(t => (JsonNode)t).ToArray()) },
                            ["description"] = "Only these event types. Default: all.",
                        },
                        ["limit"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 500, ["description"] = "At most this many (the newest). Default 50." },
                    },
                },
                Handler = args =>
                {
                    long? since = args["since_id"] is JsonNode s ? s.GetValue<long>() : (long?)null;
                    var types = args["types"] is JsonArray arr ? arr.Select(t => t?.GetValue<string>()).Where(t => t != null).ToList() : null;
                    if (types != null)
                    {
                        var unknown = types.Where(t => !Types.Contains(t)).ToList();
                        if (unknown.Count > 0) throw new McpToolException($"Unknown event type(s): {string.Join(", ", unknown)}. Use {string.Join(", ", Types)}.");
                    }
                    int limit = args["limit"] is JsonNode l ? l.GetValue<int>() : 50;
                    if (limit < 1 || limit > 500) throw new McpToolException("limit must be between 1 and 500.");

                    var events = Recent(since, types, limit);
                    return new JsonObject
                    {
                        ["feedEnabled"] = Enabled,
                        ["newestId"] = NewestId,
                        ["events"] = new JsonArray(events.Select(e => (JsonNode)e.ToJson()).ToArray()),
                    };
                },
            });
        }
    }
}
