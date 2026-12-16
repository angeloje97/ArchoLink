using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using ArchoLink.Mcp;
using UnityEngine;
using Verse;

namespace ArchoLink
{
    /// <summary>
    /// RimWorld's game state is not thread-safe: it must only be touched from the game's main thread.
    /// MCP requests arrive on background threads, so they queue their work here and wait.
    /// MainThreadPump drains the queue once per frame on the main thread, at the main menu and in a game.
    /// </summary>
    public static class MainThread
    {
        static readonly ConcurrentQueue<Action> queue = new ConcurrentQueue<Action>();
        static readonly ConcurrentQueue<Action> endOfFrameQueue = new ConcurrentQueue<Action>();

        internal static bool HasEndOfFrameWork => !endOfFrameQueue.IsEmpty;

        /// <param name="requireColony">
        /// True for tools that read colony data. False for things that also make sense at the main menu,
        /// like screenshots.
        /// </param>
        /// <param name="atEndOfFrame">
        /// True to run after the frame has finished drawing. Reading the screen only works then;
        /// earlier in the frame the engine has nothing finished to read.
        /// </param>
        public static T Run<T>(Func<T> work, bool requireColony = true, bool atEndOfFrame = false, int timeoutMs = 5000)
        {
            if (requireColony && Current.ProgramState != ProgramState.Playing)
                throw new McpToolException("No colony is loaded. Load a save or start a new game first.");

            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            (atEndOfFrame ? endOfFrameQueue : queue).Enqueue(() =>
            {
                try { done.SetResult(work()); }
                catch (Exception e) { done.SetException(e); }
            });

            try
            {
                if (!done.Task.Wait(timeoutMs))
                    throw new McpToolException("RimWorld didn't answer in time. It may be loading or frozen.");
            }
            catch (AggregateException e) when (e.InnerException != null)
            {
                // Re-throw the original exception, not the Task wrapper.
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            }
            return done.Task.Result;
        }

        /// <summary>Queues work for the main thread without waiting for it (for example, opening a window).</summary>
        public static void Post(Action work) => queue.Enqueue(() =>
        {
            try { work(); }
            catch (Exception e) { Log.Error($"[ArchoLink] Queued main-thread work failed: {e}"); }
        });

        /// <summary>Creates the per-frame pump. Call once, on the main thread, at startup.</summary>
        internal static void StartPump()
        {
            var host = new GameObject("ArchoLink.MainThreadPump");
            UnityEngine.Object.DontDestroyOnLoad(host); // survive the switch from main menu to game and back
            host.AddComponent<MainThreadPump>();
        }

        internal static void Pump()
        {
            while (queue.TryDequeue(out var action))
                action();
        }

        internal static void PumpEndOfFrame()
        {
            while (endOfFrameQueue.TryDequeue(out var action))
                action();
        }
    }

    /// <summary>
    /// A Unity component: the engine calls Update() on it every frame, whether you're at the main menu,
    /// in a game, or paused. That makes it the place to run queued work.
    /// </summary>
    public class MainThreadPump : MonoBehaviour
    {
        bool endOfFrameScheduled;

        void Update()
        {
            MainThread.Pump();

            // Work that must wait until the frame is drawn (screenshots) runs in a coroutine that
            // resumes at the end of this frame.
            if (MainThread.HasEndOfFrameWork && !endOfFrameScheduled)
            {
                endOfFrameScheduled = true;
                StartCoroutine(RunAtEndOfFrame());
            }
        }

        IEnumerator RunAtEndOfFrame()
        {
            yield return new WaitForEndOfFrame();
            endOfFrameScheduled = false;
            MainThread.PumpEndOfFrame();
        }
    }

    /// <summary>
    /// ArchoLink's per-game data. RimWorld creates one of these for every game automatically (also for
    /// saves made before ArchoLink was installed) and calls ExposeData when the game is saved or loaded.
    /// It holds the change log, so the log is stored inside the save file.
    /// It is also a backup pump for the main-thread queue; pumping twice per frame is harmless.
    /// </summary>
    public class ArchoLinkGameComponent : GameComponent
    {
        public Changes.ChangeLog ChangeLog = new Changes.ChangeLog();
        public Colonists.JoinTracker Joins = new Colonists.JoinTracker();
        /// <summary>The major-event feed's detector (issue #32). Not saved: it takes stock again after a load.</summary>
        public Events.EventDetector Events = new Events.EventDetector();
        /// <summary>The colony's AI persona: active persona, stage, scores, Auto / Lock (issues #41-#47).</summary>
        public ArchoLink.Personas.PersonaState Personas = new ArchoLink.Personas.PersonaState();
        /// <summary>The player's consent to the AI identity and the AI's memories for this save (issue #48).</summary>
        public ArchoLink.Identity.IdentityState Identity = new ArchoLink.Identity.IdentityState();

        /// <summary>The loaded game's component, or null at the main menu.</summary>
        public static ArchoLinkGameComponent Instance => Current.Game?.GetComponent<ArchoLinkGameComponent>();

        public ArchoLinkGameComponent(Game game) { }

        public override void GameComponentUpdate() => MainThread.Pump();

        public override void GameComponentTick()
        {
            Joins.Tick();
            Events.Tick();
            ArchoLink.Personas.PersonaRuntime.Tick(Personas);
        }

        public override void FinalizeInit()
        {
            ArchoLink.Identity.IdentityRuntime.Init(Identity); // first: the persona header depends on consent
            ArchoLink.Personas.PersonaRuntime.Init(Personas);
        }

        public override void ExposeData()
        {
            Scribe_Deep.Look(ref ChangeLog, "changeLog");
            Scribe_Deep.Look(ref Joins, "joins");
            Scribe_Deep.Look(ref Personas, "personas");
            Scribe_Deep.Look(ref Identity, "identity");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                Personas ??= new ArchoLink.Personas.PersonaState(); // saves made before personas: the default persona
                Identity ??= new ArchoLink.Identity.IdentityState(); // saves made before #48: ask on load, no memories
                ChangeLog ??= new Changes.ChangeLog();
                Joins ??= new Colonists.JoinTracker(); // older saves: backfilled on the first check
            }
        }
    }
}
