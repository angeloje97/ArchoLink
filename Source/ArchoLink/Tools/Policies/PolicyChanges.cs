using System.Collections.Generic;
using System.Linq;
using ArchoLink.Changes;
using RimWorld;
using Verse;

namespace ArchoLink.Tools.Policies
{
    // The undoable edits the policy tools make. Each one is a small before/after value that the
    // change log can write either way (see Changes/Change.cs and the add-mcp-tool skill).
    // Policies are remembered by kind + id, never as objects, so the log still loads and makes sense
    // after a policy is deleted; colonists are remembered by their ThingID for the same reason.

    static class PawnLookup
    {
        public static Pawn ById(string id) =>
            PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.FirstOrDefault(p => p.ThingID == id);

        /// <summary>The change-log key for one policy, used to group edits under the action that created it.</summary>
        public static string PolicyKey(string kindKey, int id) => $"policy:{kindKey}:{id}";
    }

    /// <summary>Base for a change to one setting of one policy.</summary>
    public abstract class PolicySettingChange : Change
    {
        protected string kindKey;
        protected int policyId;
        protected string policyLabel;

        protected PolicySettingChange() { }

        protected PolicySettingChange(PolicyKind kind, Policy policy)
        {
            kindKey = kind.Key;
            policyId = policy.id;
            policyLabel = PlainText.Plain(policy.label);
        }

        protected PolicyKind Kind => PolicyKind.FromKey(kindKey);
        protected Policy Policy => Kind?.ById(policyId);
        protected string PolicyName => $"{Kind?.Title ?? kindKey} policy '{policyLabel}'";

        public override IEnumerable<string> DependsOnKeys => new[] { PawnLookup.PolicyKey(kindKey, policyId) };

        public override string Unavailable
        {
            get
            {
                if (Kind == null) return $"unknown policy kind '{kindKey}'";
                if (Policy == null) return $"the {PolicyName} no longer exists";
                return null;
            }
        }

        public override string CurrentText => Unavailable == null ? Describe(Current()) : "unknown";

        public override bool IsAt(bool after) => Equals(Current(), after ? AfterValue : BeforeValue);
        public override string BeforeText => Describe(BeforeValue);
        public override string AfterText => Describe(AfterValue);

        protected abstract object BeforeValue { get; }
        protected abstract object AfterValue { get; }
        protected abstract object Current();
        protected abstract string Describe(object value);

        public override void ExposeData()
        {
            Scribe_Values.Look(ref kindKey, "kind");
            Scribe_Values.Look(ref policyId, "policyId");
            Scribe_Values.Look(ref policyLabel, "policyLabel");
        }
    }

    /// <summary>Allow or forbid one item in an apparel, food or reading policy.</summary>
    public class PolicyItemChange : PolicySettingChange
    {
        ThingDef item;
        bool before, after;

        public PolicyItemChange() { }

        public PolicyItemChange(PolicyKind kind, Policy policy, ThingDef item, bool before, bool after) : base(kind, policy)
        {
            this.item = item;
            this.before = before;
            this.after = after;
        }

        public override string Label => $"{PolicyName}: {(item != null ? PolicyKind.ItemLabel(item) : "removed item")}";
        public override string Unavailable => base.Unavailable ?? (item == null ? "an item in this change no longer exists (was a mod removed?)" : null);
        protected override object BeforeValue => before;
        protected override object AfterValue => after;
        protected override object Current() => Kind.ItemFilter(Policy).Allows(item);
        protected override string Describe(object v) => (bool)v ? "allowed" : "not allowed";
        public override void SetTo(bool atAfter) => Kind.ItemFilter(Policy).SetAllow(item, atAfter ? after : before);

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Defs.Look(ref item, "item");
            Scribe_Values.Look(ref before, "before");
            Scribe_Values.Look(ref after, "after");
        }
    }

    /// <summary>Turn one special filter ("Allow rotten", a reading policy's book effect) on or off.</summary>
    public class PolicySpecialFilterChange : PolicySettingChange
    {
        SpecialThingFilterDef filter;
        bool before, after;

        public PolicySpecialFilterChange() { }

        public PolicySpecialFilterChange(PolicyKind kind, Policy policy, SpecialThingFilterDef filter, bool before, bool after) : base(kind, policy)
        {
            this.filter = filter;
            this.before = before;
            this.after = after;
        }

        public override string Label => $"{PolicyName}: {(filter != null ? PlainText.Plain(filter.LabelCap) : "removed filter")}";
        public override string Unavailable => base.Unavailable ?? (filter == null ? "a filter in this change no longer exists (was a mod removed?)" : null);
        protected override object BeforeValue => before;
        protected override object AfterValue => after;
        protected override object Current() => Kind.SpecialFilterTarget(Policy).Allows(filter);
        protected override string Describe(object v) => (bool)v ? "allowed" : "not allowed";
        public override void SetTo(bool atAfter) => Kind.SpecialFilterTarget(Policy).SetAllow(filter, atAfter ? after : before);

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Defs.Look(ref filter, "filter");
            Scribe_Values.Look(ref before, "before");
            Scribe_Values.Look(ref after, "after");
        }
    }

    /// <summary>The hit point range (0 to 1 = 0% to 100%) of an apparel policy.</summary>
    public class PolicyHitPointsChange : PolicySettingChange
    {
        FloatRange before, after;

        public PolicyHitPointsChange() { }

        public PolicyHitPointsChange(PolicyKind kind, Policy policy, FloatRange before, FloatRange after) : base(kind, policy)
        {
            this.before = before;
            this.after = after;
        }

        public override string Label => $"{PolicyName}: hit points";
        protected override object BeforeValue => before;
        protected override object AfterValue => after;
        protected override object Current() => Kind.ItemFilter(Policy).AllowedHitPointsPercents;
        protected override string Describe(object v) => Text((FloatRange)v);
        public static string Text(FloatRange r) => $"{Percent(r.min)}-{Percent(r.max)}%";
        public static int Percent(float f) => (int)System.Math.Round(f * 100f);
        public override void SetTo(bool atAfter) => Kind.ItemFilter(Policy).AllowedHitPointsPercents = atAfter ? after : before;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref before, "before");
            Scribe_Values.Look(ref after, "after");
        }
    }

    /// <summary>The quality range of an apparel policy.</summary>
    public class PolicyQualityChange : PolicySettingChange
    {
        QualityRange before, after;

        public PolicyQualityChange() { }

        public PolicyQualityChange(PolicyKind kind, Policy policy, QualityRange before, QualityRange after) : base(kind, policy)
        {
            this.before = before;
            this.after = after;
        }

        public override string Label => $"{PolicyName}: quality";
        protected override object BeforeValue => before;
        protected override object AfterValue => after;
        protected override object Current() => Kind.ItemFilter(Policy).AllowedQualityLevels;
        protected override string Describe(object v) => Text((QualityRange)v);
        public static string Text(QualityRange r) => r.min == r.max ? r.min.ToString() : $"{r.min}-{r.max}";
        public override void SetTo(bool atAfter) => Kind.ItemFilter(Policy).AllowedQualityLevels = atAfter ? after : before;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref before, "before");
            Scribe_Values.Look(ref after, "after");
        }
    }

    /// <summary>A policy's name.</summary>
    public class PolicyRenameChange : PolicySettingChange
    {
        string before, after;

        public PolicyRenameChange() { }

        public PolicyRenameChange(PolicyKind kind, Policy policy, string after) : base(kind, policy)
        {
            before = policy.label;
            this.after = after;
        }

        public override string Label => $"{PolicyName}: name";
        protected override object BeforeValue => before;
        protected override object AfterValue => after;
        protected override object Current() => Policy.label;
        protected override string Describe(object v) => $"'{PlainText.Plain((string)v)}'";
        public override void SetTo(bool atAfter) => Policy.label = atAfter ? after : before;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref before, "before");
            Scribe_Values.Look(ref after, "after");
        }
    }

    /// <summary>One setting of one drug in a drug policy, such as Beer's "for joy" tick box.</summary>
    public class DrugEntryChange : PolicySettingChange
    {
        /// <summary>Settings the tools can change, in the order the game's drug policy window shows them.</summary>
        public static readonly string[] Fields =
            { "forAddiction", "forJoy", "scheduled", "daysFrequency", "onlyIfMoodBelow", "onlyIfJoyBelow", "takeToInventory" };

        ThingDef drug;
        string setting;
        float before, after;

        public DrugEntryChange() { }

        public DrugEntryChange(PolicyKind kind, Policy policy, ThingDef drug, string field, float after) : base(kind, policy)
        {
            this.drug = drug;
            setting = field;
            before = Get(Entry(policy, drug), field);
            this.after = after;
        }

        static DrugPolicyEntry Entry(Policy policy, ThingDef drug)
        {
            var p = (DrugPolicy)policy;
            for (int i = 0; i < p.Count; i++)
                if (p[i].drug == drug) return p[i];
            return null;
        }

        public static float Get(DrugPolicyEntry e, string field) => field switch
        {
            "forAddiction" => e.allowedForAddiction ? 1 : 0,
            "forJoy" => e.allowedForJoy ? 1 : 0,
            "scheduled" => e.allowScheduled ? 1 : 0,
            "daysFrequency" => e.daysFrequency,
            "onlyIfMoodBelow" => e.onlyIfMoodBelow,
            "onlyIfJoyBelow" => e.onlyIfJoyBelow,
            "takeToInventory" => e.takeToInventory,
            _ => throw new System.ArgumentException("unknown drug setting " + field),
        };

        static void Set(DrugPolicyEntry e, string field, float v)
        {
            switch (field)
            {
                case "forAddiction": e.allowedForAddiction = v != 0; break;
                case "forJoy": e.allowedForJoy = v != 0; break;
                case "scheduled": e.allowScheduled = v != 0; break;
                case "daysFrequency": e.daysFrequency = v; break;
                case "onlyIfMoodBelow": e.onlyIfMoodBelow = v; break;
                case "onlyIfJoyBelow": e.onlyIfJoyBelow = v; break;
                case "takeToInventory":
                    e.takeToInventory = (int)v;
                    e.takeToInventoryTempBuffer = null; // the window's text box cache; let it refresh
                    break;
                default: throw new System.ArgumentException("unknown drug setting " + field);
            }
        }

        public static string Text(string field, float v) => field switch
        {
            "forAddiction" or "forJoy" or "scheduled" => v != 0 ? "yes" : "no",
            "onlyIfMoodBelow" or "onlyIfJoyBelow" => v >= 1f ? "any" : $"{PolicyHitPointsChange.Percent(v)}%",
            "daysFrequency" => $"every {v:0.##} days",
            _ => ((int)v).ToString(),
        };

        public override string Label => $"{PolicyName}: {(drug != null ? PolicyKind.ItemLabel(drug) : "removed drug")} {setting}";

        public override string Unavailable
        {
            get
            {
                string reason = base.Unavailable;
                if (reason != null) return reason;
                if (drug == null) return "a drug in this change no longer exists (was a mod removed?)";
                if (Entry(Policy, drug) == null) return $"the {PolicyName} has no row for {PolicyKind.ItemLabel(drug)}";
                return null;
            }
        }

        protected override object BeforeValue => before;
        protected override object AfterValue => after;
        protected override object Current() => Get(Entry(Policy, drug), setting);
        protected override string Describe(object v) => Text(setting, (float)v);
        public override bool IsAt(bool atAfter) => System.Math.Abs((float)Current() - (atAfter ? after : before)) < 0.0001f;
        public override void SetTo(bool atAfter) => Set(Entry(Policy, drug), setting, atAfter ? after : before);

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Defs.Look(ref drug, "drug");
            Scribe_Values.Look(ref setting, "field");
            Scribe_Values.Look(ref before, "before");
            Scribe_Values.Look(ref after, "after");
        }
    }

    /// <summary>Which policy of one kind a colonist follows.</summary>
    public class PolicyAssignChange : Change
    {
        string pawnId, pawnName, kindKey;
        int beforeId, afterId;
        string beforeLabel, afterLabel;

        Pawn cachedPawn;

        public PolicyAssignChange() { }

        public PolicyAssignChange(Pawn pawn, PolicyKind kind, Policy before, Policy after)
        {
            pawnId = pawn.ThingID;
            pawnName = ColonyTools.FullName(pawn);
            cachedPawn = pawn;
            kindKey = kind.Key;
            beforeId = before.id;
            beforeLabel = PlainText.Plain(before.label);
            afterId = after.id;
            afterLabel = PlainText.Plain(after.label);
        }

        PolicyKind Kind => PolicyKind.FromKey(kindKey);

        Pawn Pawn
        {
            get
            {
                if (cachedPawn == null || cachedPawn.Discarded) cachedPawn = PawnLookup.ById(pawnId);
                return cachedPawn;
            }
        }

        public override string Label => $"{pawnName}: {Kind?.Title ?? kindKey} policy";
        public override string BeforeText => $"'{beforeLabel}'";
        public override string AfterText => $"'{afterLabel}'";

        public override string CurrentText
        {
            get
            {
                if (Unavailable != null) return "unknown";
                Policy p = Kind.Get(Pawn);
                return p == null ? "none" : $"'{PlainText.Plain(p.label)}'";
            }
        }

        public override string Unavailable
        {
            get
            {
                if (Kind == null) return $"unknown policy kind '{kindKey}'";
                Pawn pawn = Pawn;
                if (pawn == null) return $"{pawnName} is no longer in this world";
                if (pawn.Dead) return $"{pawnName} is dead";
                if (Kind.Get(pawn) == null) return $"{pawnName} can't have a {kindKey} policy any more";
                if (Kind.ById(beforeId) == null) return $"the {kindKey} policy '{beforeLabel}' no longer exists";
                if (Kind.ById(afterId) == null) return $"the {kindKey} policy '{afterLabel}' no longer exists";
                return null;
            }
        }

        public override bool IsAt(bool after) => Kind.Get(Pawn)?.id == (after ? afterId : beforeId);

        public override IEnumerable<string> DependsOnKeys => new[] { PawnLookup.PolicyKey(kindKey, afterId) };

        public override void SetTo(bool after)
        {
            Kind.Set(Pawn, Kind.ById(after ? afterId : beforeId));
            // Otherwise Better Pawn Control's Assign tab puts the old policy back when it opens (#9).
            Compat.BetterPawnControl.SaveAssign(Pawn);
        }

        public override void ExposeData()
        {
            Scribe_Values.Look(ref pawnId, "pawnId");
            Scribe_Values.Look(ref pawnName, "pawnName");
            Scribe_Values.Look(ref kindKey, "kind");
            Scribe_Values.Look(ref beforeId, "beforeId");
            Scribe_Values.Look(ref afterId, "afterId");
            Scribe_Values.Look(ref beforeLabel, "beforeLabel");
            Scribe_Values.Look(ref afterLabel, "afterLabel");
        }
    }

    /// <summary>
    /// A policy existing or not: creating one (exists after) or deleting one (gone after).
    /// Deleting first moves everyone who follows the policy to a replacement; undoing the delete
    /// re-creates the policy from its saved copy, with the same id, name and place in the list,
    /// and moves those pawns back.
    /// </summary>
    public class PolicyPresenceChange : Change
    {
        string kindKey;
        PolicySnapshot snapshot;
        int index;
        bool existsAfter;
        List<string> pawnIds = new List<string>();
        List<string> pawnNames = new List<string>();
        int replacementId = -1;
        string replacementLabel;

        public PolicyPresenceChange() { }

        /// <summary>Create: the policy is added at the end of the list.</summary>
        public static PolicyPresenceChange Create(PolicyKind kind, PolicySnapshot snapshot, int index) => new PolicyPresenceChange
        {
            kindKey = kind.Key,
            snapshot = snapshot,
            index = index,
            existsAfter = true,
        };

        /// <summary>Delete: <paramref name="followers"/> move to <paramref name="replacement"/>.</summary>
        public static PolicyPresenceChange Delete(PolicyKind kind, Policy policy, List<Pawn> followers, Policy replacement) => new PolicyPresenceChange
        {
            kindKey = kind.Key,
            snapshot = kind.Snapshot(policy),
            index = kind.IndexOf(policy),
            existsAfter = false,
            pawnIds = followers.Select(p => p.ThingID).ToList(),
            pawnNames = followers.Select(ColonyTools.FullName).ToList(),
            replacementId = replacement.id,
            replacementLabel = PlainText.Plain(replacement.label),
        };

        PolicyKind Kind => PolicyKind.FromKey(kindKey);

        public override string Label => $"{Kind?.Title ?? kindKey} policy '{PlainText.Plain(snapshot?.label)}'";
        public override string BeforeText => Text(!existsAfter);
        public override string AfterText => Text(existsAfter);

        string Text(bool exists)
        {
            if (pawnIds.Count == 0) return exists ? "exists" : "doesn't exist";
            string who = pawnNames.Count <= 5 ? string.Join(", ", pawnNames) : $"{pawnIds.Count} pawns";
            return exists ? $"exists, followed by {who}" : $"deleted, {who} moved to '{replacementLabel}'";
        }

        public override string CurrentText => Unavailable == null ? (Kind.ById(snapshot.id) != null ? "exists" : "doesn't exist") : "unknown";

        public override string Unavailable
        {
            get
            {
                if (Kind == null || snapshot == null) return $"unknown policy kind '{kindKey}'";
                if (pawnIds.Count > 0 && Kind.ById(replacementId) == null)
                    return $"the replacement {kindKey} policy '{replacementLabel}' no longer exists";
                return null;
            }
        }

        public override bool IsAt(bool after) => (Kind.ById(snapshot.id) != null) == (after ? existsAfter : !existsAfter);

        // Creating a policy makes later edits to it (and assignments to it) its children in the change log.
        public override string CreatesKey => existsAfter && snapshot != null ? PawnLookup.PolicyKey(kindKey, snapshot.id) : null;

        public override void SetTo(bool after)
        {
            PolicyKind kind = Kind;
            bool exist = after ? existsAfter : !existsAfter;
            Policy current = kind.ById(snapshot.id);

            if (exist)
            {
                if (current != null) return;
                Policy policy = kind.Recreate(snapshot);
                kind.Insert(policy, index);
                foreach (string id in pawnIds)
                {
                    Pawn pawn = PawnLookup.ById(id);
                    if (pawn != null && kind.Get(pawn) != null) kind.Set(pawn, policy);
                }
            }
            else
            {
                if (current == null) return;
                // Keep the latest settings, so bringing it back restores exactly what was removed.
                snapshot = kind.Snapshot(current);
                index = kind.IndexOf(current);
                kind.Remove(current);

                Policy replacement = (pawnIds.Count > 0 ? kind.ById(replacementId) : null) ?? kind.Default;
                // Nobody may be left following a policy that no longer exists.
                foreach (Pawn pawn in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead)
                    if (kind.Get(pawn) == current) kind.Set(pawn, replacement);
            }
        }

        public override void ExposeData()
        {
            Scribe_Values.Look(ref kindKey, "kind");
            Scribe_Deep.Look(ref snapshot, "snapshot");
            Scribe_Values.Look(ref index, "index");
            Scribe_Values.Look(ref existsAfter, "existsAfter");
            Scribe_Collections.Look(ref pawnIds, "pawnIds", LookMode.Value);
            Scribe_Collections.Look(ref pawnNames, "pawnNames", LookMode.Value);
            Scribe_Values.Look(ref replacementId, "replacementId", -1);
            Scribe_Values.Look(ref replacementLabel, "replacementLabel");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                pawnIds ??= new List<string>();
                pawnNames ??= new List<string>();
            }
        }
    }
}
