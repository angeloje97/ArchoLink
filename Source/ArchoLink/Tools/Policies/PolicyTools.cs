using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using ArchoLink.Changes;
using ArchoLink.Mcp;
using RimWorld;
using Verse;

namespace ArchoLink.Tools.Policies
{
    /// <summary>
    /// Tools for the Assign tab's policies: apparel, food, drug and reading. Read tools list and inspect
    /// them; create/edit/delete/assign change the game through the change log, so each call is one
    /// undoable action.
    /// </summary>
    public static class PolicyTools
    {
        const string KindDescription = "Policy kind: apparel, food, drug or reading.";
        const string ModeDescription =
            "\"allowed\", \"disallowed\", or \"both\" (default). For drug policies, allowed means colonists may take " +
            "the drug for joy or on a schedule; use for addiction alone does not count.";

        public static void Register(McpServer server)
        {
            // ---------------------------------------------------------------- read-only tools

            server.AddTool(new McpTool
            {
                Name = "list_policies",
                Description =
                    "List the colony's apparel, food, drug and reading policies (Assign tab) with their ids, which one " +
                    "is the default for new colonists, and how many colonists follow each.",
                ReadOnly = true,
                InputSchema = Schema(Prop("kind", "string", "Optional. Only this kind: apparel, food, drug or reading.")),
                Handler = args =>
                {
                    string kind = Str(args, "kind");
                    return MainThread.Run(() => ListPolicies(kind));
                },
            });

            server.AddTool(new McpTool
            {
                Name = "get_policy",
                Description =
                    "Details of one policy: which items it allows and forbids, its special filters, and the colonists " +
                    "following it. Apparel policies also have hit point (percent) and quality limits; other kinds " +
                    "don't have those in RimWorld. Drug policies list each drug's settings instead of an item filter. " +
                    "Reading policies also list allowed book effects.",
                ReadOnly = true,
                InputSchema = Schema(new[] { "kind", "policy" },
                    Prop("kind", "string", KindDescription),
                    Prop("policy", "string", "The policy's name or id from list_policies.")),
                Handler = args =>
                {
                    string kind = Str(args, "kind"), policy = Str(args, "policy");
                    return MainThread.Run(() => GetPolicy(PolicyKind.Parse(kind), policy));
                },
            });

            server.AddTool(new McpTool
            {
                Name = "find_policies_by_items",
                Description =
                    "Find the policies that allow all of the given items, and the policies that forbid all of them. " +
                    "Items are matched by name or defName, ignoring case. Without kind, every kind that covers all " +
                    "the items is searched (beer is both food and a drug).",
                ReadOnly = true,
                InputSchema = Schema(new[] { "items" },
                    Prop("items", "array", "Item names, e.g. [\"duster\", \"cowboy hat\"].", new JsonObject { ["type"] = "string" }),
                    Prop("kind", "string", "Optional. " + KindDescription),
                    Prop("mode", "string", ModeDescription)),
                Handler = args =>
                {
                    List<string> items = StrList(args, "items");
                    if (items.Count == 0) throw new McpToolException("Pass at least one item name in items.");
                    string kind = Str(args, "kind"), mode = ParseMode(Str(args, "mode"));
                    return MainThread.Run(() => FindPoliciesByItems(items, kind, mode));
                },
            });

            server.AddTool(new McpTool
            {
                Name = "list_colonists_by_policy",
                Description = "List the colonists who follow one policy.",
                ReadOnly = true,
                InputSchema = Schema(new[] { "kind", "policy" },
                    Prop("kind", "string", KindDescription),
                    Prop("policy", "string", "The policy's name or id from list_policies.")),
                Handler = args =>
                {
                    string kind = Str(args, "kind"), policy = Str(args, "policy");
                    return MainThread.Run(() => ColonistsByPolicy(PolicyKind.Parse(kind), policy));
                },
            });

            server.AddTool(new McpTool
            {
                Name = "list_colonists_by_item",
                Description =
                    "List the colonists whose policy allows an item, and those whose policy forbids it, with the policy " +
                    "responsible. Without kind, every kind of policy that covers the item is checked.",
                ReadOnly = true,
                InputSchema = Schema(new[] { "item" },
                    Prop("item", "string", "An item name or defName, e.g. \"beer\"."),
                    Prop("kind", "string", "Optional. " + KindDescription),
                    Prop("mode", "string", ModeDescription)),
                Handler = args =>
                {
                    string item = Str(args, "item");
                    if (string.IsNullOrWhiteSpace(item)) throw new McpToolException("Pass an item name.");
                    string kind = Str(args, "kind"), mode = ParseMode(Str(args, "mode"));
                    return MainThread.Run(() => ColonistsByItem(item, kind, mode));
                },
            });

            // ---------------------------------------------------------------- tools that change the game

            server.AddTool(new McpTool
            {
                Name = "create_policy",
                Description =
                    "Create a new policy with the game's defaults for a new one, or as a copy of another policy of the " +
                    "same kind. Change its items with edit_policy. The change is logged and can be undone with undo.",
                ReadOnly = false,
                InputSchema = Schema(new[] { "kind", "name" },
                    Prop("kind", "string", KindDescription),
                    Prop("name", "string", "The new policy's name. Must not match another policy of this kind."),
                    Prop("copyFrom", "string", "Optional. Name or id of a policy of the same kind to copy settings from.")),
                Handler = args =>
                {
                    string kind = Str(args, "kind"), name = Str(args, "name"), copy = Str(args, "copyFrom");
                    return MainThread.Run(() => CreatePolicy(PolicyKind.Parse(kind), name, copy));
                },
            });

            server.AddTool(new McpTool
            {
                Name = "edit_policy",
                Description =
                    "Edit one policy. allow/disallow take item names, category names (e.g. \"Headgear\", \"Meals\") " +
                    "or \"all\". hitPoints and quality exist only on apparel policies. For drug policies, allow turns on " +
                    "\"for joy\" and disallow turns off \"for joy\" and \"scheduled\" (use for addiction is left alone); " +
                    "disallow is applied first, then allow, so allow wins for overlapping items. " +
                    "Use drugs for full control. All edits in one call are one action in the change log and can be " +
                    "undone together with undo.",
                ReadOnly = false,
                InputSchema = Schema(new[] { "kind", "policy" },
                    Prop("kind", "string", KindDescription),
                    Prop("policy", "string", "The policy's name or id from list_policies."),
                    Prop("rename", "string", "Optional. A new name."),
                    Prop("allow", "array", "Optional. Items or categories to allow.", new JsonObject { ["type"] = "string" }),
                    Prop("disallow", "array", "Optional. Items or categories to forbid.", new JsonObject { ["type"] = "string" }),
                    Prop("specialFilters", "object",
                        "Optional. Special filters from get_policy to turn on (true) or off (false), e.g. " +
                        "{\"Allow rotten\": false}. For reading policies these are the book effects."),
                    Prop("hitPoints", "object",
                        "Apparel only. Allowed hit points in percent, e.g. {\"min\": 50, \"max\": 100}. Leave out a side to keep it."),
                    Prop("quality", "object",
                        "Apparel only. Allowed quality range, e.g. {\"min\": \"Normal\", \"max\": \"Legendary\"}. Levels: " +
                        string.Join(", ", Enum.GetNames(typeof(QualityCategory))) + "."),
                    Prop("drugs", "object",
                        "Drug only. Drug name to settings, e.g. {\"Beer\": {\"forJoy\": true, \"onlyIfJoyBelow\": 30}}. " +
                        "Settings: forAddiction, forJoy, scheduled (true/false); daysFrequency (days between scheduled doses); " +
                        "onlyIfMoodBelow, onlyIfJoyBelow (0-100 percent, 100 = always); takeToInventory (how many to carry).")),
                Handler = args =>
                {
                    var edit = new PolicyEdit
                    {
                        Rename = Str(args, "rename"),
                        Allow = StrList(args, "allow"),
                        Disallow = StrList(args, "disallow"),
                        SpecialFilters = args["specialFilters"] as JsonObject,
                        HitPoints = args["hitPoints"] as JsonObject,
                        Quality = args["quality"] as JsonObject,
                        Drugs = args["drugs"] as JsonObject,
                    };
                    string kind = Str(args, "kind"), policy = Str(args, "policy");
                    return MainThread.Run(() => EditPolicy(PolicyKind.Parse(kind), policy, edit));
                },
            });

            server.AddTool(new McpTool
            {
                Name = "delete_policy",
                Description =
                    "Delete a policy. Colonists (and other pawns) following it move to the replacement policy, the " +
                    "default one if none is given. The change is logged and can be undone with undo, which brings the " +
                    "policy back with its settings and moves those colonists back to it.",
                ReadOnly = false,
                InputSchema = Schema(new[] { "kind", "policy" },
                    Prop("kind", "string", KindDescription),
                    Prop("policy", "string", "The policy's name or id from list_policies."),
                    Prop("replacement", "string", "Optional. Name or id of the policy its followers move to.")),
                Handler = args =>
                {
                    string kind = Str(args, "kind"), policy = Str(args, "policy"), repl = Str(args, "replacement");
                    return MainThread.Run(() => DeletePolicy(PolicyKind.Parse(kind), policy, repl));
                },
            });

            server.AddTool(new McpTool
            {
                Name = "assign_policy",
                Description =
                    "Assign a policy to one or more colonists. The change is logged and can be undone with undo.",
                ReadOnly = false,
                InputSchema = Schema(new[] { "kind", "policy" },
                    Prop("kind", "string", KindDescription),
                    Prop("policy", "string", "The policy's name or id from list_policies."),
                    Prop("colonists", "array", "Colonist names or ids from list_colonists.", new JsonObject { ["type"] = "string" }),
                    Prop("allColonists", "boolean", "Optional. true assigns it to every colonist instead of a list.")),
                Handler = args =>
                {
                    List<string> colonists = StrList(args, "colonists");
                    bool all = args["allColonists"]?.GetValue<bool>() ?? false;
                    if (colonists.Count == 0 && !all)
                        throw new McpToolException("Pass colonists (names or ids), or allColonists: true.");
                    string kind = Str(args, "kind"), policy = Str(args, "policy");
                    return MainThread.Run(() => AssignPolicy(PolicyKind.Parse(kind), policy, colonists, all));
                },
            });
        }

        // ==================================================================== read

        static JsonNode ListPolicies(string kindFilter)
        {
            IEnumerable<PolicyKind> kinds = kindFilter == null ? PolicyKind.All : new[] { PolicyKind.Parse(kindFilter) };
            List<Pawn> colonists = ColonyTools.Colonists().ToList();
            var result = new JsonObject();
            foreach (PolicyKind kind in kinds)
            {
                var list = new JsonArray();
                Policy def = kind.Default;
                foreach (Policy p in kind.Policies())
                {
                    list.Add(new JsonObject
                    {
                        ["id"] = p.id,
                        ["name"] = PlainText.Plain(p.label),
                        ["default"] = p == def,
                        ["colonists"] = colonists.Count(c => kind.Get(c) == p),
                    });
                }
                result[kind.Key] = list;
            }
            return result;
        }

        static JsonNode GetPolicy(PolicyKind kind, string name)
        {
            Policy policy = kind.Find(name);
            var json = new JsonObject
            {
                ["kind"] = kind.Key,
                ["id"] = policy.id,
                ["name"] = PlainText.Plain(policy.label),
                ["default"] = policy == kind.Default,
                ["colonists"] = ColonistArray(ColonyTools.Colonists().Where(c => kind.Get(c) == policy)),
            };

            if (kind == PolicyKind.Drug)
            {
                var drugs = new JsonArray();
                var d = (DrugPolicy)policy;
                for (int i = 0; i < d.Count; i++)
                {
                    DrugPolicyEntry e = d[i];
                    var row = new JsonObject
                    {
                        ["drug"] = PolicyKind.ItemLabel(e.drug),
                        ["allowed"] = e.allowedForJoy || e.allowScheduled,
                    };
                    foreach (string field in DrugEntryChange.Fields)
                        row[field] = DrugValueJson(field, DrugEntryChange.Get(e, field));
                    drugs.Add(row);
                }
                json["drugs"] = drugs;
                json["note"] = "onlyIfMoodBelow and onlyIfJoyBelow are percents (100 = no limit). daysFrequency and " +
                               "onlyIf... apply to scheduled use. Drug policies have no hit point or quality limits.";
                return json;
            }

            ThingFilter filter = kind.ItemFilter(policy);
            var allowed = new JsonArray();
            var disallowed = new JsonArray();
            foreach (ThingDef item in kind.Items)
                (filter.Allows(item) ? allowed : disallowed).Add(PolicyKind.ItemLabel(item));
            json[kind == PolicyKind.Reading ? "allowedBooks" : "allowed"] = allowed;
            json[kind == PolicyKind.Reading ? "disallowedBooks" : "disallowed"] = disallowed;

            ThingFilter specialTarget = kind.SpecialFilterTarget(policy);
            if (kind.SpecialFilters.Count > 0)
            {
                var specials = new JsonArray();
                foreach (SpecialThingFilterDef sf in kind.SpecialFilters)
                    specials.Add(new JsonObject { ["name"] = PlainText.Plain(sf.LabelCap), ["allowed"] = specialTarget.Allows(sf) });
                json[kind == PolicyKind.Reading ? "bookEffects" : "specialFilters"] = specials;
            }

            if (kind.HasHitPointsAndQuality)
            {
                FloatRange hp = filter.AllowedHitPointsPercents;
                QualityRange q = filter.AllowedQualityLevels;
                json["hitPoints"] = new JsonObject { ["min"] = PolicyHitPointsChange.Percent(hp.min), ["max"] = PolicyHitPointsChange.Percent(hp.max) };
                json["quality"] = new JsonObject { ["min"] = q.min.ToString(), ["max"] = q.max.ToString() };
            }
            else
            {
                json["note"] = $"{kind.Title} policies have no hit point or quality limits in RimWorld; only apparel policies do.";
            }

            if (kind == PolicyKind.Reading && ModsConfig.AnomalyActive && specialTarget != null)
            {
                FloatRange mb = specialTarget.AllowedMentalBreakChance;
                json["mentalBreakChancePerHour"] = new JsonObject
                {
                    ["min"] = PolicyHitPointsChange.Percent(mb.min),
                    ["max"] = PolicyHitPointsChange.Percent(mb.max),
                };
            }
            return json;
        }

        static JsonNode FindPoliciesByItems(List<string> names, string kindFilter, string mode)
        {
            List<PolicyKind> kinds = kindFilter == null ? PolicyKind.All.ToList() : new List<PolicyKind> { PolicyKind.Parse(kindFilter) };
            List<ThingDef> universe = kinds.SelectMany(k => k.Items).Distinct().ToList();
            string where = kindFilter == null ? "items any policy can set" : $"{kinds[0].Key} policy items";
            List<ThingDef> items = names.Select(n => ItemLookup.FindItem(n, universe, where)).Distinct().ToList();

            var result = new JsonObject
            {
                ["items"] = new JsonArray(items.Select(i => (JsonNode)PolicyKind.ItemLabel(i)).ToArray()),
            };
            var notCovered = new JsonArray();
            foreach (PolicyKind kind in kinds)
            {
                List<ThingDef> outside = items.Where(i => !kind.Items.Contains(i)).ToList();
                if (outside.Count > 0)
                {
                    if (kindFilter != null || outside.Count < items.Count)
                        notCovered.Add($"{kind.Key}: {string.Join(", ", outside.Select(PolicyKind.ItemLabel))} can't be set in a {kind.Key} policy");
                    continue;
                }
                var entry = new JsonObject();
                if (mode != "disallowed")
                    entry["allowing"] = PolicyArray(kind.Policies().Where(p => items.All(i => kind.Allows(p, i))));
                if (mode != "allowed")
                    entry["disallowing"] = PolicyArray(kind.Policies().Where(p => items.All(i => !kind.Allows(p, i))));
                result[kind.Key] = entry;
            }
            if (notCovered.Count > 0) result["skipped"] = notCovered;
            return result;
        }

        static JsonNode ColonistsByPolicy(PolicyKind kind, string name)
        {
            Policy policy = kind.Find(name);
            return new JsonObject
            {
                ["kind"] = kind.Key,
                ["policy"] = PolicyKind.Describe(policy),
                ["colonists"] = ColonistArray(ColonyTools.Colonists().Where(c => kind.Get(c) == policy)),
            };
        }

        static JsonNode ColonistsByItem(string name, string kindFilter, string mode)
        {
            List<PolicyKind> kinds = kindFilter == null ? PolicyKind.All.ToList() : new List<PolicyKind> { PolicyKind.Parse(kindFilter) };
            List<ThingDef> universe = kinds.SelectMany(k => k.Items).Distinct().ToList();
            ThingDef item = ItemLookup.FindItem(name, universe,
                kindFilter == null ? "items any policy can set" : $"{kinds[0].Key} policy items");

            var result = new JsonObject { ["item"] = PolicyKind.ItemLabel(item) };
            List<Pawn> colonists = ColonyTools.Colonists().ToList();
            foreach (PolicyKind kind in kinds.Where(k => k.Items.Contains(item)))
            {
                var allowed = new JsonArray();
                var disallowed = new JsonArray();
                foreach (Pawn pawn in colonists)
                {
                    Policy p = kind.Get(pawn);
                    if (p == null) continue;
                    var row = new JsonObject
                    {
                        ["id"] = pawn.ThingID,
                        ["name"] = ColonyTools.FullName(pawn),
                        ["policy"] = PlainText.Plain(p.label),
                    };
                    (kind.Allows(p, item) ? allowed : disallowed).Add(row);
                }
                var entry = new JsonObject();
                if (mode != "disallowed") entry["allowed"] = allowed;
                if (mode != "allowed") entry["disallowed"] = disallowed;
                result[kind.Key] = entry;
            }
            return result;
        }

        // ==================================================================== write

        static JsonNode CreatePolicy(PolicyKind kind, string name, string copyFrom)
        {
            string label = CheckNewName(kind, name, null);
            Policy source = copyFrom != null ? kind.Find(copyFrom) : null;

            // Let the game build a new policy with its usual defaults, copy what we need from it, and take it
            // straight back out. The change log then adds it (and can remove it again on undo).
            Policy made = kind.MakeNew();
            PolicySnapshot snapshot;
            int index;
            try
            {
                made.label = label;
                if (source != null) made.CopyFrom(source);
                snapshot = kind.Snapshot(made);
                index = kind.IndexOf(made);
            }
            finally
            {
                kind.Remove(made);
            }

            ChangeRecord record = ChangeLog.Require().Apply(
                "create_policy",
                source != null
                    ? $"Created {kind.Key} policy '{label}' as a copy of '{PlainText.Plain(source.label)}'"
                    : $"Created {kind.Key} policy '{label}'",
                new List<Change> { PolicyPresenceChange.Create(kind, snapshot, index) });

            JsonObject result = record.ToJson(includeChanges: true);
            result["policy"] = new JsonObject { ["kind"] = kind.Key, ["id"] = snapshot.id, ["name"] = label };
            return result;
        }

        class PolicyEdit
        {
            public string Rename;
            public List<string> Allow, Disallow;
            public JsonObject SpecialFilters, HitPoints, Quality, Drugs;
        }

        static JsonNode EditPolicy(PolicyKind kind, string name, PolicyEdit edit)
        {
            Policy policy = kind.Find(name);
            string policyName = PlainText.Plain(policy.label);
            var changes = new List<Change>();

            // Validate and build every change first; nothing is written until ChangeLog.Apply.
            if (edit.Rename != null)
                changes.Add(new PolicyRenameChange(kind, policy, CheckNewName(kind, edit.Rename, policy)));

            List<ThingDef> allow = edit.Allow.SelectMany(n => Expand(n, kind)).Distinct().ToList();
            List<ThingDef> disallow = edit.Disallow.SelectMany(n => Expand(n, kind)).Distinct().ToList();
            List<ThingDef> explicitAllow = edit.Allow
                .Select(n => ItemLookup.FindExplicitItem(n, kind.Items)).Where(d => d != null).Distinct().ToList();
            List<ThingDef> explicitDisallow = edit.Disallow
                .Select(n => ItemLookup.FindExplicitItem(n, kind.Items)).Where(d => d != null).Distinct().ToList();
            List<ThingDef> both = explicitAllow.Intersect(explicitDisallow).ToList();
            if (both.Count > 0)
                throw new McpToolException(
                    $"These are in both allow and disallow: {string.Join(", ", both.Take(10).Select(PolicyKind.ItemLabel))}. Nothing was changed.");

            if (kind == PolicyKind.Drug)
            {
                // allow/disallow are shorthands for drug settings; "drugs" can override them per drug.
                var settings = new Dictionary<(ThingDef, string), float>();
                foreach (ThingDef d in disallow)
                {
                    settings[(d, "forJoy")] = 0;
                    settings[(d, "scheduled")] = 0;
                }
                foreach (ThingDef d in allow) settings[(d, "forJoy")] = 1;
                if (edit.Drugs != null)
                    foreach (var pair in edit.Drugs)
                    {
                        ThingDef drug = ItemLookup.FindItem(pair.Key, kind.Items, "drugs");
                        if (!(pair.Value is JsonObject fields) || fields.Count == 0)
                            throw new McpToolException($"drugs.{pair.Key} must be an object of settings, e.g. {{\"forJoy\": true}}.");
                        foreach (var f in fields)
                            settings[(drug, CanonicalField(f.Key))] = DrugValue(pair.Key, CanonicalField(f.Key), f.Value);
                    }
                foreach (var s in settings)
                {
                    if (!HasEntry((DrugPolicy)policy, s.Key.Item1))
                        throw new McpToolException($"The policy has no row for {PolicyKind.ItemLabel(s.Key.Item1)}.");
                    changes.Add(new DrugEntryChange(kind, policy, s.Key.Item1, s.Key.Item2, s.Value));
                }
            }
            else
            {
                if (edit.Drugs != null)
                    throw new McpToolException("drugs only applies to drug policies. Use allow/disallow. Nothing was changed.");
                ThingFilter filter = kind.ItemFilter(policy);
                var desired = new Dictionary<ThingDef, bool>();
                foreach (ThingDef d in disallow) desired[d] = false;
                foreach (ThingDef d in allow) desired[d] = true;
                foreach (var item in desired)
                    changes.Add(new PolicyItemChange(kind, policy, item.Key, filter.Allows(item.Key), item.Value));
            }

            if (edit.SpecialFilters != null)
            {
                ThingFilter target = kind.SpecialFilterTarget(policy);
                if (target == null) throw new McpToolException($"{kind.Title} policies have no special filters. Nothing was changed.");
                foreach (var pair in edit.SpecialFilters)
                {
                    SpecialThingFilterDef sf = ItemLookup.FindSpecialFilter(pair.Key, kind);
                    bool on;
                    try { on = pair.Value.GetValue<bool>(); }
                    catch { throw new McpToolException($"specialFilters.{pair.Key} must be true or false. Nothing was changed."); }
                    changes.Add(new PolicySpecialFilterChange(kind, policy, sf, target.Allows(sf), on));
                }
            }

            if (edit.HitPoints != null || edit.Quality != null)
            {
                if (!kind.HasHitPointsAndQuality)
                    throw new McpToolException(
                        $"{kind.Title} policies have no hit point or quality limits in RimWorld; only apparel policies do. Nothing was changed.");
                ThingFilter filter = kind.ItemFilter(policy);
                if (edit.HitPoints != null)
                {
                    FloatRange cur = filter.AllowedHitPointsPercents;
                    float min = Percent(edit.HitPoints, "min", cur.min), max = Percent(edit.HitPoints, "max", cur.max);
                    if (min > max) throw new McpToolException("hitPoints.min is above hitPoints.max. Nothing was changed.");
                    changes.Add(new PolicyHitPointsChange(kind, policy, cur, new FloatRange(min, max)));
                }
                if (edit.Quality != null)
                {
                    QualityRange cur = filter.AllowedQualityLevels;
                    QualityCategory min = Quality(edit.Quality, "min", cur.min), max = Quality(edit.Quality, "max", cur.max);
                    if (min > max) throw new McpToolException("quality.min is above quality.max. Nothing was changed.");
                    changes.Add(new PolicyQualityChange(kind, policy, cur, new QualityRange(min, max)));
                }
            }

            if (changes.Count == 0)
                throw new McpToolException("Nothing to edit. Pass rename, allow, disallow, specialFilters, hitPoints, quality or drugs.");

            ChangeRecord record = ChangeLog.Require().Apply(
                "edit_policy",
                $"Edited {kind.Key} policy '{policyName}'",
                changes);

            if (record == null)
                return new JsonObject { ["changed"] = 0, ["note"] = "The policy already had those settings; nothing was changed or logged." };

            JsonObject result = record.ToJson(includeChanges: true);
            result["unchanged"] = changes.Count - record.Changes.Count;
            return result;
        }

        static JsonNode DeletePolicy(PolicyKind kind, string name, string replacementName)
        {
            Policy policy = kind.Find(name);
            List<Policy> all = kind.Policies();
            if (all.Count <= 1)
                throw new McpToolException($"'{PlainText.Plain(policy.label)}' is the only {kind.Key} policy; the game needs at least one.");

            Policy replacement = replacementName != null
                ? kind.Find(replacementName)
                : (kind.Default != policy ? kind.Default : all.First(p => p != policy));
            if (replacement == policy)
                throw new McpToolException("The replacement must be a different policy. Nothing was changed.");

            // Everyone following it, including prisoners, slaves and pawns away in caravans.
            List<Pawn> followers = PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.Where(p => kind.Get(p) == policy).ToList();

            ChangeRecord record = ChangeLog.Require().Apply(
                "delete_policy",
                $"Deleted {kind.Key} policy '{PlainText.Plain(policy.label)}'" +
                (followers.Count > 0 ? $", moving {followers.Count} pawn(s) to '{PlainText.Plain(replacement.label)}'" : ""),
                new List<Change> { PolicyPresenceChange.Delete(kind, policy, followers, replacement) });

            JsonObject result = record.ToJson(includeChanges: true);
            result["moved"] = ColonistArray(followers);
            result["movedTo"] = PolicyKind.Describe(replacement);
            return result;
        }

        static JsonNode AssignPolicy(PolicyKind kind, string name, List<string> colonistNames, bool all)
        {
            Policy policy = kind.Find(name);
            List<Pawn> pawns = all
                ? ColonyTools.Colonists().Where(p => kind.Get(p) != null).ToList()
                : colonistNames.Select(ColonyTools.FindColonist).Distinct().ToList();

            var changes = new List<Change>();
            foreach (Pawn pawn in pawns)
            {
                Policy current = kind.Get(pawn);
                if (current == null)
                    throw new McpToolException($"{ColonyTools.FullName(pawn)} can't have a {kind.Key} policy. Nothing was changed.");
                changes.Add(new PolicyAssignChange(pawn, kind, current, policy));
            }

            string who = pawns.Count == 1 ? ColonyTools.FullName(pawns[0]) : $"{pawns.Count} colonists";
            ChangeRecord record = ChangeLog.Require().Apply(
                "assign_policy",
                $"Assigned {kind.Key} policy '{PlainText.Plain(policy.label)}' to {who}",
                changes);

            if (record == null)
                return new JsonObject { ["changed"] = 0, ["note"] = "Those colonists already follow that policy; nothing was changed or logged." };

            JsonObject result = record.ToJson(includeChanges: true);
            result["unchanged"] = changes.Count - record.Changes.Count;
            return result;
        }

        // ==================================================================== helpers

        static IEnumerable<ThingDef> Expand(string name, PolicyKind kind)
        {
            string t = name.Trim();
            if (t == "*" || t.Equals("all", StringComparison.OrdinalIgnoreCase)) return kind.Items;
            return ItemLookup.FindItemsOrCategory(name, kind);
        }

        static string CheckNewName(PolicyKind kind, string name, Policy self)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new McpToolException("The policy name can't be empty.");
            string label = name.Trim();
            Policy clash = kind.Policies().FirstOrDefault(p => p != self &&
                string.Equals(PlainText.Plain(p.label), label, StringComparison.OrdinalIgnoreCase));
            if (clash != null)
                throw new McpToolException($"There is already a {kind.Key} policy called '{PlainText.Plain(clash.label)}'. Pick another name.");
            return label;
        }

        static bool HasEntry(DrugPolicy p, ThingDef drug)
        {
            for (int i = 0; i < p.Count; i++)
                if (p[i].drug == drug) return true;
            return false;
        }

        static string CanonicalField(string name)
        {
            string f = DrugEntryChange.Fields.FirstOrDefault(x => x.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (f != null) return f;
            // Friendly synonyms: RimWorld's UI calls joy "recreation" in places.
            switch (name.Trim().ToLowerInvariant())
            {
                case "forrecreation": return "forJoy";
                case "onlyifrecreationbelow": return "onlyIfJoyBelow";
                case "allowedforaddiction": return "forAddiction";
                case "allowedforjoy": return "forJoy";
                case "allowscheduled": return "scheduled";
            }
            throw new McpToolException($"Unknown drug setting '{name}'. Settings: {string.Join(", ", DrugEntryChange.Fields)}. Nothing was changed.");
        }

        /// <summary>A drug setting from JSON, in the unit the game stores (0-1 for percents).</summary>
        static float DrugValue(string drug, string field, JsonNode value)
        {
            string where = $"drugs.{drug}.{field}";
            try
            {
                switch (field)
                {
                    case "forAddiction":
                    case "forJoy":
                    case "scheduled":
                        return value.GetValue<bool>() ? 1 : 0;
                    case "onlyIfMoodBelow":
                    case "onlyIfJoyBelow":
                        float pct = value.GetValue<float>();
                        if (pct < 0 || pct > 100) throw new McpToolException($"{where} must be from 0 to 100.");
                        return pct / 100f;
                    case "daysFrequency":
                        float days = value.GetValue<float>();
                        if (days < 0.1f || days > 60f) throw new McpToolException($"{where} must be from 0.1 to 60 days.");
                        return days;
                    case "takeToInventory":
                        int n = value.GetValue<int>();
                        if (n < 0 || n > 100) throw new McpToolException($"{where} must be a whole number from 0 to 100.");
                        return n;
                }
            }
            catch (McpToolException) { throw; }
            catch { }
            throw new McpToolException($"{where} has the wrong type: forAddiction/forJoy/scheduled take true or false, the others numbers. Nothing was changed.");
        }

        static JsonNode DrugValueJson(string field, float v) => field switch
        {
            "forAddiction" or "forJoy" or "scheduled" => v != 0,
            "onlyIfMoodBelow" or "onlyIfJoyBelow" => PolicyHitPointsChange.Percent(v),
            "takeToInventory" => (int)v,
            _ => (double)Math.Round(v, 2),
        };

        static float Percent(JsonObject range, string side, float current)
        {
            JsonNode node = range[side];
            if (node == null) return current;
            float v;
            try { v = node.GetValue<float>(); }
            catch { throw new McpToolException($"hitPoints.{side} must be a number from 0 to 100. Nothing was changed."); }
            if (v < 0 || v > 100) throw new McpToolException($"hitPoints.{side} must be from 0 to 100. Nothing was changed.");
            return v / 100f;
        }

        static QualityCategory Quality(JsonObject range, string side, QualityCategory current)
        {
            JsonNode node = range[side];
            if (node == null) return current;
            string text = null;
            try { text = node.GetValue<string>(); } catch { }
            if (text != null && Enum.TryParse(text.Trim(), ignoreCase: true, out QualityCategory q) && Enum.IsDefined(typeof(QualityCategory), q) && !int.TryParse(text, out _))
                return q;
            throw new McpToolException(
                $"quality.{side} must be one of {string.Join(", ", Enum.GetNames(typeof(QualityCategory)))}. Nothing was changed.");
        }

        static string ParseMode(string mode)
        {
            if (mode == null) return "both";
            string m = mode.Trim().ToLowerInvariant();
            if (m == "allowed" || m == "disallowed" || m == "both") return m;
            if (m == "allow") return "allowed";
            if (m == "disallow" || m == "forbidden" || m == "not allowed") return "disallowed";
            throw new McpToolException("mode must be allowed, disallowed or both.");
        }

        static JsonArray PolicyArray(IEnumerable<Policy> policies) =>
            new JsonArray(policies.Select(p => (JsonNode)new JsonObject { ["id"] = p.id, ["name"] = PlainText.Plain(p.label) }).ToArray());

        static JsonArray ColonistArray(IEnumerable<Pawn> pawns) =>
            new JsonArray(pawns.Select(p => (JsonNode)new JsonObject { ["id"] = p.ThingID, ["name"] = ColonyTools.FullName(p) }).ToArray());

        static string Str(JsonObject args, string name)
        {
            JsonNode node = args[name];
            if (node == null) return null;
            try { string s = node.GetValue<string>(); return string.IsNullOrWhiteSpace(s) ? null : s; }
            catch { throw new McpToolException($"{name} must be text."); }
        }

        /// <summary>An array of strings, or a single string, as a list.</summary>
        static List<string> StrList(JsonObject args, string name)
        {
            JsonNode node = args[name];
            if (node == null) return new List<string>();
            if (node is JsonArray array)
            {
                var list = new List<string>();
                foreach (JsonNode n in array)
                {
                    string s;
                    try { s = n?.GetValue<string>(); }
                    catch { throw new McpToolException($"Every entry of {name} must be text."); }
                    if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
                }
                return list;
            }
            string single = Str(args, name);
            return single == null ? new List<string>() : new List<string> { single };
        }

        static JsonObject Schema(params (string name, JsonObject prop)[] props) => Schema(null, props);

        static JsonObject Schema(string[] required, params (string name, JsonObject prop)[] props)
        {
            var properties = new JsonObject();
            foreach (var (name, prop) in props) properties[name] = prop;
            var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
            if (required != null) schema["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray());
            return schema;
        }

        static (string, JsonObject) Prop(string name, string type, string description, JsonObject items = null)
        {
            var prop = new JsonObject { ["type"] = type, ["description"] = description };
            if (items != null) prop["items"] = items;
            return (name, prop);
        }
    }
}
