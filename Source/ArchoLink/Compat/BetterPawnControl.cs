using System;
using System.Collections.Generic;
using System.Reflection;
using Verse;

namespace ArchoLink.Compat
{
    /// <summary>
    /// Support for the Better Pawn Control mod (packageId voult.betterpawncontrol).
    ///
    /// Better Pawn Control keeps its own copy of every colonist's work priorities, policy assignments
    /// (apparel, food, drugs, reading...) and schedule, one copy per "work/assign/schedule policy".
    /// When the player opens the Work, Assign or Schedule tab it writes its copy back onto the colonists,
    /// and when the tab closes it saves what the tab shows. So a change made from outside the tab is
    /// silently undone the next time the tab opens (issue #9).
    ///
    /// The fix: after ArchoLink changes a colonist, ask Better Pawn Control to save that colonist's current
    /// state into its active policy, exactly as it does when its own tab closes. Its methods are internal,
    /// so they are called through reflection. If the mod isn't loaded, or a future version renames
    /// them, everything here quietly does nothing (with one warning in the log).
    /// </summary>
    public static class BetterPawnControl
    {
        const string WorkManagerType = "BetterPawnControl.WorkManager";
        const string AssignManagerType = "BetterPawnControl.AssignManager";
        const string ScheduleManagerType = "BetterPawnControl.ScheduleManager";

        static readonly Dictionary<string, MethodInfo> saveMethods = new Dictionary<string, MethodInfo>();
        static bool searched;
        static bool warned;

        /// <summary>True when Better Pawn Control is loaded and ArchoLink could find its save methods.</summary>
        public static bool Active
        {
            get
            {
                Init();
                return saveMethods.Count > 0;
            }
        }

        /// <summary>Call after changing a colonist's work priorities.</summary>
        public static void SaveWork(Pawn pawn) => Save(WorkManagerType, pawn);

        /// <summary>Call after changing a colonist's apparel, food, drug or reading policy.</summary>
        public static void SaveAssign(Pawn pawn) => Save(AssignManagerType, pawn);

        /// <summary>Call after changing a colonist's schedule.</summary>
        public static void SaveSchedule(Pawn pawn) => Save(ScheduleManagerType, pawn);

        static void Save(string managerType, Pawn pawn)
        {
            Init();
            if (pawn == null || !saveMethods.TryGetValue(managerType, out MethodInfo save)) return;

            // Better Pawn Control files the saved state under the policy active on the map you're looking
            // at. For a colonist on another map that would be the wrong policy, so leave them alone; its
            // tabs only show (and only reload) colonists on the current map anyway.
            if (pawn.MapHeld == null || pawn.MapHeld != Find.CurrentMap) return;

            try
            {
                save.Invoke(null, new object[] { new List<Pawn> { pawn } });
            }
            catch (Exception e)
            {
                if (!warned)
                {
                    warned = true;
                    Log.Warning($"[ArchoLink] Couldn't update Better Pawn Control's saved policy; its tab may undo " +
                                $"ArchoLink's changes when opened. {(e as TargetInvocationException)?.InnerException?.Message ?? e.Message}");
                }
            }
        }

        static void Init()
        {
            if (searched) return;
            searched = true;
            if (!ModsConfig.IsActive("voult.betterpawncontrol")) return;

            foreach (string typeName in new[] { WorkManagerType, AssignManagerType, ScheduleManagerType })
            {
                Type type = GenTypes.GetTypeInAnyAssembly(typeName);
                MethodInfo method = type?.GetMethod("SaveCurrentState",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                    null, new[] { typeof(List<Pawn>) }, null);
                if (method != null)
                    saveMethods[typeName] = method;
                else
                    Log.Warning($"[ArchoLink] Better Pawn Control is active but {typeName}.SaveCurrentState wasn't found " +
                                "(a newer version?). Its tabs may undo ArchoLink's changes when opened.");
            }
        }
    }
}
