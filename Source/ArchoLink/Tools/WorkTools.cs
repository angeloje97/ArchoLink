using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using ArchoLink.Changes;
using ArchoLink.Mcp;
using RimWorld;
using Verse;

namespace ArchoLink.Tools
{
    /// <summary>
    /// Tools that change the Work tab. This is also the reference example of a mutating tool:
    /// it builds a list of Changes and passes them to ChangeLog.Apply, which writes, logs and makes them undoable.
    /// </summary>
    public static class WorkTools
    {
        public static void Register(McpServer server)
        {
            server.AddTool(new McpTool
            {
                Name = "set_work_priorities",
                Description =
                    "Set Work tab priorities for one colonist. priorities maps work types (defName or label, as in " +
                    "get_work_priorities) to a number: 1 is highest, 4 is lowest, 0 turns the work off. " +
                    "If the colony doesn't use manual priorities (useWorkPriorities false), any non-zero number " +
                    "just turns the work on. The change is logged and can be undone with undo.",
                ReadOnly = false,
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
                        ["priorities"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["description"] = "Work type to priority, e.g. {\"Cooking\": 1, \"Hauling\": 0}.",
                            ["additionalProperties"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 4 },
                        },
                    },
                    ["required"] = new JsonArray("colonist", "priorities"),
                },
                Handler = args =>
                {
                    string colonist = args["colonist"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(colonist))
                        throw new McpToolException("Pass a colonist name or id. Call list_colonists to see them.");
                    if (!(args["priorities"] is JsonObject wanted) || wanted.Count == 0)
                        throw new McpToolException("Pass priorities, e.g. {\"Cooking\": 1}.");

                    // Read the JSON here (off the main thread); touch the game only inside MainThread.Run.
                    var requested = new List<(string work, int priority)>();
                    foreach (var pair in wanted)
                    {
                        int value;
                        try { value = pair.Value.GetValue<int>(); }
                        catch { throw new McpToolException($"The priority for '{pair.Key}' must be a whole number from 0 to 4."); }
                        if (value < 0 || value > 4)
                            throw new McpToolException($"The priority for '{pair.Key}' must be from 0 to 4, not {value}.");
                        requested.Add((pair.Key, value));
                    }

                    return MainThread.Run(() => SetWorkPriorities(colonist, requested));
                },
            });
        }

        static JsonNode SetWorkPriorities(string colonist, List<(string work, int priority)> requested)
        {
            Pawn pawn = ColonyTools.FindColonist(colonist);
            if (pawn.workSettings == null || !pawn.workSettings.EverWork)
                throw new McpToolException($"{ColonyTools.FullName(pawn)} can't be given work.");

            bool manual = Find.PlaySettings.useWorkPriorities;
            var changes = new List<Change>();
            foreach (var (work, priority) in requested)
            {
                WorkTypeDef def = FindWorkType(work);
                if (priority != 0 && pawn.WorkTypeIsDisabled(def))
                    throw new McpToolException($"{ColonyTools.FullName(pawn)} can never do {def.labelShort}. Nothing was changed.");

                // Without manual priorities the game shows every enabled job as 3.
                int value = !manual && priority > 0 ? 3 : priority;
                changes.Add(new WorkPriorityChange(pawn, def, pawn.workSettings.GetPriority(def), value));
            }

            ChangeRecord record = ChangeLog.Require().Apply(
                "set_work_priorities",
                $"Set {changes.Count} work priorit{(changes.Count == 1 ? "y" : "ies")} for {ColonyTools.FullName(pawn)}",
                changes);

            if (record == null)
                return new JsonObject { ["changed"] = 0, ["note"] = "Those priorities were already set; nothing was changed or logged." };

            var result = record.ToJson(includeChanges: true);
            result["unchanged"] = changes.Count - record.Changes.Count;
            if (Compat.BetterPawnControl.Active)
            {
                result["note"] = pawn.MapHeld != null && pawn.MapHeld == Find.CurrentMap
                    ? "Better Pawn Control is installed: the change was also saved into its active work policy, so its Work tab keeps it."
                    : "Better Pawn Control is installed and this colonist isn't on the map being viewed, so its work policy " +
                      "wasn't updated. Opening the Work tab while viewing their map may put the old priorities back.";
            }
            return result;
        }

        static WorkTypeDef FindWorkType(string name)
        {
            string wanted = name.Trim();
            List<WorkTypeDef> all = DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(w => w.visible).ToList();
            WorkTypeDef def =
                all.FirstOrDefault(w => string.Equals(w.defName, wanted, StringComparison.OrdinalIgnoreCase)) ??
                all.FirstOrDefault(w => string.Equals(PlainText.Plain(w.labelShort), wanted, StringComparison.OrdinalIgnoreCase)) ??
                all.FirstOrDefault(w => string.Equals(PlainText.Plain(w.label), wanted, StringComparison.OrdinalIgnoreCase));
            return def ?? throw new McpToolException(
                $"No work type called '{name}'. Work types: {string.Join(", ", all.Select(w => w.defName))}. Nothing was changed.");
        }
    }

    /// <summary>One colonist's priority for one work type.</summary>
    public class WorkPriorityChange : Change
    {
        // Saved. The colonist is kept as an id, not a Pawn, so the log still loads if they die or leave.
        string pawnId;
        string pawnName;
        WorkTypeDef work;
        int before;
        int after;

        Pawn cachedPawn;

        public WorkPriorityChange() { } // for loading

        public WorkPriorityChange(Pawn pawn, WorkTypeDef work, int before, int after)
        {
            pawnId = pawn.ThingID;
            pawnName = ColonyTools.FullName(pawn);
            cachedPawn = pawn;
            this.work = work;
            this.before = before;
            this.after = after;
        }

        Pawn Pawn
        {
            get
            {
                if (cachedPawn == null || cachedPawn.Discarded)
                    cachedPawn = PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.FirstOrDefault(p => p.ThingID == pawnId);
                return cachedPawn;
            }
        }

        public override string Label => $"{pawnName}: {(work != null ? PlainText.Plain(work.labelShort) : "unknown work type")}";
        public override string BeforeText => PriorityText(before);
        public override string AfterText => PriorityText(after);
        public override string CurrentText => Unavailable == null ? PriorityText(Pawn.workSettings.GetPriority(work)) : "unknown";

        public override string Unavailable
        {
            get
            {
                if (work == null) return "a work type from this change no longer exists (was a mod removed?)";
                Pawn pawn = Pawn;
                if (pawn == null) return $"{pawnName} is no longer in this world";
                if (pawn.Dead) return $"{pawnName} is dead";
                if (pawn.workSettings == null || !pawn.workSettings.EverWork) return $"{pawnName} can't be given work any more";
                return null;
            }
        }

        public override bool IsAt(bool atAfter) => Pawn.workSettings.GetPriority(work) == (atAfter ? after : before);

        public override void SetTo(bool atAfter)
        {
            Pawn.workSettings.SetPriority(work, atAfter ? after : before);
            // Better Pawn Control keeps its own copy of priorities and writes it back when the Work tab
            // opens, which silently reverted this change (#9). Update its copy too.
            Compat.BetterPawnControl.SaveWork(Pawn);
        }

        static string PriorityText(int p) => p == 0 ? "off" : p.ToString();

        public override void ExposeData()
        {
            Scribe_Values.Look(ref pawnId, "pawnId");
            Scribe_Values.Look(ref pawnName, "pawnName");
            Scribe_Defs.Look(ref work, "work");
            Scribe_Values.Look(ref before, "before");
            Scribe_Values.Look(ref after, "after");
        }
    }
}
