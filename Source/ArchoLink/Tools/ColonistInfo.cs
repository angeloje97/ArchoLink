using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using RimWorld;
using Verse;

namespace ArchoLink.Tools
{
    /// <summary>
    /// Builds the detailed colonist report for get_colonist_info.
    /// Must run on the main thread (ColonyTools wraps it in MainThread.Run).
    /// </summary>
    public static class ColonistInfo
    {
        public static JsonObject Describe(Pawn pawn)
        {
            return new JsonObject
            {
                ["id"] = pawn.ThingID,
                ["name"] = ColonyTools.FullName(pawn),
                ["shortName"] = PlainText.Plain(pawn.LabelShort),
                ["gender"] = pawn.gender.ToString(),
                ["ageBiological"] = pawn.ageTracker?.AgeBiologicalYears,
                ["drafted"] = pawn.Drafted,
                ["currentActivity"] = PlainText.Activity(pawn),
                ["joined"] = Joined(pawn),
                ["backstory"] = Backstory(pawn),
                ["traits"] = Traits(pawn),
                ["skills"] = Skills(pawn),
                ["mood"] = Mood(pawn),
                ["needs"] = Needs(pawn),
                ["health"] = Health(pawn),
                ["gear"] = Gear(pawn),
                ["policies"] = Policies(pawn),
            };
        }

        /// <summary>When and how they joined (see Colonists/JoinTracker.cs), or null if not known yet.</summary>
        static JsonNode Joined(Pawn pawn)
        {
            var joins = ArchoLinkGameComponent.Instance?.Joins;
            if (joins == null) return null;
            if (joins.For(pawn) == null) joins.Check(); // joined in the last few seconds
            return joins.For(pawn)?.ToJson();
        }

        static JsonNode Backstory(Pawn pawn)
        {
            if (pawn.story == null) return null;
            return new JsonObject
            {
                ["childhood"] = PlainText.Plain(pawn.story.Childhood?.TitleCapFor(pawn.gender)),
                ["adulthood"] = PlainText.Plain(pawn.story.Adulthood?.TitleCapFor(pawn.gender)),
            };
        }

        static JsonNode Traits(Pawn pawn)
        {
            var list = new JsonArray();
            if (pawn.story?.traits == null) return list;
            foreach (Trait trait in pawn.story.traits.allTraits)
                list.Add(PlainText.Plain(trait.LabelCap));
            return list;
        }

        static JsonNode Skills(Pawn pawn)
        {
            var list = new JsonArray();
            if (pawn.skills == null) return list;
            foreach (SkillRecord skill in pawn.skills.skills)
            {
                list.Add(new JsonObject
                {
                    ["skill"] = skill.def.defName,
                    ["level"] = skill.TotallyDisabled ? null : skill.Level,
                    ["passion"] = skill.passion.ToString(), // None, Minor, Major
                    ["disabled"] = skill.TotallyDisabled,
                });
            }
            return list;
        }

        static JsonNode Mood(Pawn pawn)
        {
            Need_Mood mood = pawn.needs?.mood;
            if (mood == null) return null;

            var thoughts = new JsonArray();
            var groups = new List<Thought>();
            mood.thoughts.GetDistinctMoodThoughtGroups(groups);
            foreach (Thought thought in groups.OrderBy(t => mood.thoughts.MoodOffsetOfGroup(t)))
            {
                thoughts.Add(new JsonObject
                {
                    ["thought"] = PlainText.Plain(thought.LabelCap),
                    ["moodEffect"] = Round(mood.thoughts.MoodOffsetOfGroup(thought)),
                });
            }

            var breaker = pawn.mindState?.mentalBreaker;
            return new JsonObject
            {
                ["percent"] = Percent(mood.CurLevelPercentage),
                ["breakThresholds"] = breaker == null ? null : new JsonObject
                {
                    ["minor"] = Percent(breaker.BreakThresholdMinor),
                    ["major"] = Percent(breaker.BreakThresholdMajor),
                    ["extreme"] = Percent(breaker.BreakThresholdExtreme),
                },
                ["inMentalState"] = PlainText.Plain(pawn.MentalStateDef?.label),
                ["thoughts"] = thoughts,
            };
        }

        static JsonNode Needs(Pawn pawn)
        {
            var needs = new JsonObject();
            if (pawn.needs == null) return needs;
            foreach (Need need in pawn.needs.AllNeeds)
            {
                if (need is Need_Mood) continue; // reported under "mood"
                // Keyed by the label shown in the Needs tab ("Recreation", not "Joy"); fall back to the
                // defName if a mod leaves the label empty or two needs share one.
                string label = PlainText.Plain(need.LabelCap);
                if (string.IsNullOrEmpty(label) || needs.ContainsKey(label)) label = need.def.defName;
                needs[label] = Percent(need.CurLevelPercentage);
            }
            return needs;
        }

        static JsonNode Health(Pawn pawn)
        {
            var health = pawn.health;
            if (health == null) return null;

            var conditions = new JsonArray();
            foreach (Hediff hediff in health.hediffSet.hediffs)
            {
                if (!hediff.Visible) continue;
                var condition = new JsonObject
                {
                    ["condition"] = PlainText.Plain(hediff.LabelCap),
                    ["bodyPart"] = PlainText.Plain(hediff.Part?.LabelCap),
                    ["severity"] = PlainText.Plain(hediff.SeverityLabel), // e.g. injury damage points, or null
                    ["bleeding"] = hediff.Bleeding,
                    ["permanent"] = hediff.IsPermanent(),            // scars and old wounds
                };
                if (hediff.def.tendable)
                {
                    condition["tended"] = hediff.IsTended();
                    // True when a doctor could treat it right now (untended, or a tend that has worn off).
                    condition["needsTending"] = hediff.TendableNow();
                }
                conditions.Add(condition);
            }

            var capacities = new JsonObject();
            foreach (PawnCapacityDef capacity in DefDatabase<PawnCapacityDef>.AllDefsListForReading)
            {
                if (!capacity.showOnHumanlikes) continue;
                capacities[capacity.defName] = Percent(health.capacities.GetLevel(capacity));
            }

            return new JsonObject
            {
                ["summaryPercent"] = Percent(health.summaryHealth.SummaryHealthPercent),
                ["downed"] = pawn.Downed,
                ["needsTending"] = health.HasHediffsNeedingTend(),
                ["conditions"] = conditions,
                ["capacities"] = capacities,
            };
        }

        static JsonNode Gear(Pawn pawn)
        {
            var apparel = new JsonArray();
            if (pawn.apparel != null)
                foreach (Apparel item in pawn.apparel.WornApparel)
                    apparel.Add(PlainText.Plain(item.LabelCap));

            var inventory = new JsonArray();
            if (pawn.inventory != null)
                foreach (Thing item in pawn.inventory.innerContainer)
                    inventory.Add(PlainText.Plain(item.LabelCap));

            return new JsonObject
            {
                ["weapon"] = PlainText.Plain(pawn.equipment?.Primary?.LabelCap),
                ["apparel"] = apparel,
                ["inventory"] = inventory,
            };
        }

        static JsonNode Policies(Pawn pawn)
        {
            return new JsonObject
            {
                ["apparel"] = PlainText.Plain(pawn.outfits?.CurrentApparelPolicy?.label),
                ["food"] = PlainText.Plain(pawn.foodRestriction?.CurrentFoodPolicy?.label),
                ["drugs"] = PlainText.Plain(pawn.drugs?.CurrentPolicy?.label),
            };
        }

        static int Percent(float fraction) => (int)System.Math.Round(fraction * 100f);
        static double Round(float value) => System.Math.Round(value, 1);
    }
}
