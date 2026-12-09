using System.Collections.Generic;
using System.Text.Json.Nodes;
using Verse;

namespace ArchoLink.Changes
{
    public enum ChangeKind
    {
        /// <summary>A tool changed the game. Holds the list of changes.</summary>
        Action,
        /// <summary>An earlier Action was undone. RefId is that action's id.</summary>
        Undo,
        /// <summary>An undone Action was applied again. RefId is that action's id.</summary>
        Redo,
    }

    /// <summary>One line of the change log: an action, or the undo/redo of one.</summary>
    public class ChangeRecord : IExposable
    {
        public int Id;
        public ChangeKind Kind;

        /// <summary>For Undo and Redo: the id of the Action they act on. 0 for an Action.</summary>
        public int RefId;

        /// <summary>The MCP tool that made it (e.g. "set_work_priorities", "undo"), or "log window".</summary>
        public string Tool;

        /// <summary>Who asked for it: "AI" (an MCP tool) or "Player" (a button in the log window).</summary>
        public string Source;

        /// <summary>One line describing the action, e.g. "Set 3 work priorities for James Scotti".</summary>
        public string Summary;

        /// <summary>When it happened, in the colony's calendar and on the player's clock.</summary>
        public string GameTime;
        public string RealTime;

        /// <summary>For an Action: true while it is undone (and can be redone).</summary>
        public bool Undone;

        /// <summary>For an Action: every individual edit it made. Empty for Undo and Redo.</summary>
        public List<Change> Changes = new List<Change>();

        public void ExposeData()
        {
            Scribe_Values.Look(ref Id, "id");
            Scribe_Values.Look(ref Kind, "kind");
            Scribe_Values.Look(ref RefId, "refId");
            Scribe_Values.Look(ref Tool, "tool");
            Scribe_Values.Look(ref Source, "source");
            Scribe_Values.Look(ref Summary, "summary");
            Scribe_Values.Look(ref GameTime, "gameTime");
            Scribe_Values.Look(ref RealTime, "realTime");
            Scribe_Values.Look(ref Undone, "undone");
            Scribe_Collections.Look(ref Changes, "changes", LookMode.Deep);

            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                Changes ??= new List<Change>();
                // A change whose class no longer exists (e.g. renamed in a newer ArchoLink) loads as null.
                Changes.RemoveAll(c => c == null);
            }
        }

        public JsonObject ToJson(bool includeChanges)
        {
            var json = new JsonObject
            {
                ["id"] = Id,
                ["kind"] = Kind.ToString().ToLowerInvariant(),
            };
            if (Kind != ChangeKind.Action) json["refersTo"] = RefId;
            json["tool"] = Tool;
            json["source"] = Source;
            json["summary"] = Summary;
            json["gameTime"] = GameTime;
            json["realTime"] = RealTime;
            if (Kind == ChangeKind.Action)
            {
                json["status"] = Undone ? "undone" : "applied";
                json["changeCount"] = Changes.Count;
                if (includeChanges)
                {
                    var list = new JsonArray();
                    foreach (Change c in Changes)
                        list.Add(new JsonObject { ["what"] = c.Label, ["before"] = c.BeforeText, ["after"] = c.AfterText });
                    json["changes"] = list;
                }
            }
            return json;
        }
    }
}
