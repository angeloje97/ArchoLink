using System.Collections.Generic;
using System.Linq;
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

        /// <summary>
        /// For an Action: the id of the action it belongs under, or 0. Set automatically when the action
        /// edits something an earlier action created (e.g. item edits to a policy created just before).
        /// </summary>
        public int ParentId;

        /// <summary>For Undo and Redo: every action it undid or redid, in the order it did them.</summary>
        public List<int> GroupIds = new List<int>();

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
            Scribe_Values.Look(ref ParentId, "parentId");
            Scribe_Collections.Look(ref GroupIds, "groupIds", LookMode.Value);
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
                GroupIds ??= new List<int>();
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
            if (Kind != ChangeKind.Action)
            {
                json["refersTo"] = RefId;
                if (GroupIds.Count > 1) json["actions"] = new JsonArray(GroupIds.Select(i => (JsonNode)i).ToArray());
            }
            else if (ParentId > 0)
            {
                json["parent"] = ParentId;
            }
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
