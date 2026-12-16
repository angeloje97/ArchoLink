using System;
using System.Linq;
using ArchoLink.Mcp;
using ArchoLink.Tools;
using UnityEngine;
using RimWorld;
using Verse;

namespace ArchoLink
{
    /// <summary>
    /// Entry point. RimWorld creates one instance of every Mod subclass when it loads
    /// the mod's assemblies, so this constructor runs very early, before the main menu.
    /// Having a Mod subclass also gives the mod its page under Options > Mod settings.
    /// </summary>
    public class ArchoLinkMod : Mod
    {
        public static ArchoLinkSettings Settings { get; private set; }

        /// <summary>This mod's instance, used to open its settings page from elsewhere.</summary>
        public static ArchoLinkMod Instance { get; private set; }

        string portBuffer;
        bool showKey;

        // The page can be taller than the window once tutorials are open, so it sits in a scroll view.
        // IMGUI needs the content height up front; we use the height measured on the previous frame.
        Vector2 scrollPosition;
        float contentHeight = 1200f;

        public ArchoLinkMod(ModContentPack content) : base(content)
        {
            Settings = GetSettings<ArchoLinkSettings>();
            Instance = this;
            _ = Connect.ConnectionKey.Current; // creates and saves the key on first run
            // Harmony hooks (read-only): which trade row the mouse is over, for get_player_context.
            var harmony = new HarmonyLib.Harmony("Angelo.ArchoLink");
            Tools.TradeHoverPatch.Apply(harmony);
            // Counts history events (organ harvesting...) for the persona signals (issue #44). Read-only.
            Personas.PersonaSignals.Apply(harmony);
        }

        public override string SettingsCategory() => "ArchoLink";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            Rect viewRect = new Rect(0f, 0f, inRect.width - 16f, Mathf.Max(contentHeight, inRect.height));
            Widgets.BeginScrollView(inRect, ref scrollPosition, viewRect);
            var list = new Listing_Standard();
            list.Begin(viewRect);

            McpServer server = ArchoLinkStartup.Server;
            int promptPort = server?.Port ?? Settings.port;

            // Connection key first: without it no AI app can connect (issue #5).
            DrawConnectionKey(list, server, promptPort);

            // Server status
            list.GapLine();
            Text.Font = GameFont.Medium;
            list.Label("MCP server");
            Text.Font = GameFont.Small;
            if (server != null)
            {
                list.Label($"Running at {server.Url} (port {server.Port})");
                list.Label(ConnectedAppsText(server));
                GUI.color = Color.gray;
                list.Label($"Optional check: open {server.HealthUrl} in a web browser. It should show \"status\": \"ok\".");
                GUI.color = Color.white;
            }
            else
            {
                list.Label($"Not running: {ArchoLinkStartup.StartError ?? "starting..."}");
            }

            list.Gap();
            list.TextFieldNumericLabeled("Port", ref Settings.port, ref portBuffer, 1024, 65535);
            if (ArchoLinkStartup.Server != null && Settings.port != ArchoLinkStartup.Server.Port)
                list.Label("Restart RimWorld to use the new port, then run the connect command again.");

            list.Gap();
            list.CheckboxLabeled("Archotech Vision", ref Settings.archotechVision,
                "Lets connected AI assistants capture the game window to see what's happening in your colony.");
            list.CheckboxLabeled("Notify me about AI changes", ref Settings.notifyFromTools,
                "When an AI assistant changes something through ArchoLink (or undoes/redoes it), a short message appears " +
                "in the top-left corner. Big changes also leave a letter (envelope icon) listing everything that changed.");
            list.CheckboxLabeled("Let the AI send me messages", ref Settings.notifyFromAI,
                "Lets AI assistants send you in-game messages and letters on purpose, for example a reminder or a warning " +
                "about a colonist.");
            list.CheckboxLabeled("Tell AI apps about major events", ref Settings.eventFeed,
                "When a raid or other threat arrives, a game condition such as a solar flare starts or ends, or a colonist " +
                "goes down or dies, connected AI apps get a notification and can look it up with get_recent_events. " +
                "Nothing is sent to anyone else, and nothing is saved with your colony.");

            DrawIdentity(list);
            DrawPromptPermissions(list);
            DrawPersonas(list);

            // Change log
            list.GapLine();
            Text.Font = GameFont.Medium;
            list.Label("Change log");
            Text.Font = GameFont.Small;
            if (Current.Game != null)
            {
                int count = Changes.ChangeLog.ForCurrentGame?.Records.Count ?? 0;
                list.Label($"Every change an AI assistant makes is recorded with this colony's save and can be undone. {count} entries so far.");
                if (list.ButtonText("Open change log"))
                    Find.WindowStack.Add(new Changes.Dialog_ChangeLog());
            }
            else
            {
                list.Label("Every change an AI assistant makes is recorded with the colony's save. Load a colony to see its change log.");
            }

            // Any AI app: a prompt the player pastes into their AI, which walks them through the setup (#12).
            list.GapLine();
            Text.Font = GameFont.Medium;
            list.Label("Connect any AI app");
            Text.Font = GameFont.Small;
            list.Label("Copy this prompt and paste it into the AI app you use (Claude, ChatGPT, Codex or any app that can use " +
                       "a local MCP server). It includes your connection key, tells the AI how to connect to ArchoLink, and " +
                       "walks you through it step by step.");
            if (list.ButtonText("Copy setup prompt"))
                Connect.ConnectionKey.CopySetupPrompt(promptPort);
            list.Label("Tip: use your AI app's live voice conversation mode while you play, so you can talk to it " +
                       "without leaving the game. Text chat works too, but you'll be switching windows each time.");
            if (server != null && Settings.port != server.Port)
                list.Label($"The prompt uses port {server.Port}, the one running now. Copy it again after restarting with the new port.");

            // Per-app connect tutorials (collapsible; see Connect/ConnectGuides.cs to add an app)
            list.GapLine();
            Text.Font = GameFont.Medium;
            list.Label("Connect an AI app");
            Text.Font = GameFont.Small;
            list.Label("Click an app to see how to connect it. Keep RimWorld running with a colony loaded while you use it.");
            list.Gap(4f);
            Connect.ConnectGuides.DrawAll(list, Settings.port);

            contentHeight = list.CurHeight + 12f;
            list.End();
            Widgets.EndScrollView();
        }

        /// <summary>
        /// The "Connection key" section at the top of the page: what it is, the key (hidden unless asked),
        /// copy buttons, making a new key, and a warning when an app was recently refused.
        /// </summary>
        void DrawConnectionKey(Listing_Standard list, McpServer server, int port)
        {
            string key = Connect.ConnectionKey.Current;
            Text.Font = GameFont.Medium;
            list.Label("Connection key");
            Text.Font = GameFont.Small;

            if (server?.LastUnauthorizedUtc is DateTime refused && DateTime.UtcNow - refused < TimeSpan.FromHours(1))
            {
                GUI.color = ColorLibrary.RedReadable;
                list.Label($"An AI app was refused {Ago(DateTime.UtcNow - refused)} because it had no key or an old one. " +
                           "Give it a fresh setup prompt (below), then restart that app.");
                GUI.color = Color.white;
            }
            else if (!Connect.ConnectionKey.Acknowledged)
            {
                GUI.color = ColorLibrary.Gold;
                list.Label("Your AI apps need this key before they can connect. Press \"Copy setup prompt\" and paste it " +
                           "into each app's chat: the AI adds the key to its own settings.");
                GUI.color = Color.white;
            }

            list.Label("ArchoLink only accepts AI apps that send this key, so other programs on your PC can't control " +
                       "your colony. Treat it like a password: share it only with your own AI apps.");
            list.Label("Key: " + (showKey ? key : Connect.ConnectionKey.Masked(key)));

            Rect row = list.GetRect(30f);
            float w = (row.width - 18f) / 4f;
            if (Widgets.ButtonText(new Rect(row.x, row.y, w, row.height), "Copy setup prompt"))
                Connect.ConnectionKey.CopySetupPrompt(port);
            if (Widgets.ButtonText(new Rect(row.x + (w + 6f), row.y, w, row.height), "Copy key only"))
                Connect.ConnectionKey.CopyKey();
            if (Widgets.ButtonText(new Rect(row.x + 2 * (w + 6f), row.y, w, row.height), showKey ? "Hide key" : "Show key"))
                showKey = !showKey;
            if (Widgets.ButtonText(new Rect(row.x + 3 * (w + 6f), row.y, w, row.height), "Make a new key"))
            {
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                    "Make a new connection key?\n\nEvery AI app using the current key will be refused until you give it " +
                    "the new one (copy the setup prompt again and paste it into each app).",
                    () =>
                    {
                        Connect.ConnectionKey.Regenerate();
                        Messages.Message("New connection key made. Give your AI apps a fresh setup prompt.",
                            MessageTypeDefOf.CautionInput, historical: false);
                    },
                    destructive: true));
            }
        }

        /// <summary>The "AI identity and memory" section (issue #48): this save's consent and its memories.</summary>
        static void DrawIdentity(Listing_Standard list)
        {
            list.GapLine();
            Text.Font = GameFont.Medium;
            list.Label("AI identity and memory");
            Text.Font = GameFont.Small;
            var state = ArchoLinkGameComponent.Instance?.Identity;
            if (Current.ProgramState != ProgramState.Playing || state == null)
            {
                list.Label("Each colony asks once whether ArchoLink may give your AI assistant an in-game identity with memories. " +
                           "Load a colony to see or change its choice and its memories.");
                return;
            }
            string choice = state.consent switch
            {
                Identity.IdentityConsent.Allowed => "allowed (persona and memories on)",
                Identity.IdentityConsent.Declined => "not allowed (neutral voice, no memories)",
                _ => "not answered yet",
            };
            if (list.ButtonTextLabeled($"This colony: {choice}", "Review or change"))
                Find.WindowStack.Add(new Identity.Dialog_IdentityConsent(firstUse: false));
            string memory = state.consent != Identity.IdentityConsent.Allowed ? "off (identity not allowed)"
                : state.memoryOff ? $"switched off, {state.memories.Count} kept" : $"on, {state.memories.Count} memories";
            if (list.ButtonTextLabeled($"Memories: {memory}", "Open memories"))
                Find.WindowStack.Add(new Identity.Dialog_AiMemories());
            GUI.color = Color.gray;
            list.Label("Memories are saved with this colony. Your AI app may keep its own separate memory, which ArchoLink can't manage or erase.");
            GUI.color = Color.white;
        }

        /// <summary>
        /// The "Behavior-changing prompts" section (issue #49): the current permission, a way to revoke it, and
        /// the recent prompts with what happened to each (also those Always allow sent without a notice).
        /// </summary>
        static void DrawPromptPermissions(Listing_Standard list)
        {
            list.GapLine();
            Text.Font = GameFont.Medium;
            list.Label("Behavior-changing prompts");
            Text.Font = GameFont.Small;
            list.Label("Before ArchoLink sends your AI assistant instructions that change how it behaves (its persona and " +
                       "startup briefing), a notice in the bottom-right corner asks you first.");

            switch (Identity.PromptPermission.Choice)
            {
                case Identity.PromptChoice.Always:
                    if (list.ButtonTextLabeled("Permission: Always allow (no notices)", "Revoke"))
                        Identity.PromptPermission.Revoke();
                    break;
                case Identity.PromptChoice.Session:
                    if (list.ButtonTextLabeled("Permission: allowed for this game session", "Revoke"))
                        Identity.PromptPermission.Revoke();
                    break;
                default:
                    list.Label("Permission: ask every time.");
                    break;
            }

            var recent = Identity.PromptPermission.Recent;
            if (recent.Count == 0)
            {
                GUI.color = Color.gray;
                list.Label("No behavior-changing prompts since RimWorld started.");
                GUI.color = Color.white;
                return;
            }
            list.Label("Recent prompts (since RimWorld started, newest first):");
            foreach (var record in recent)
            {
                if (list.ButtonTextLabeled($"{record.Time:HH:mm}  {record.Summary}: {record.Status}", "View"))
                    Find.WindowStack.Add(new Identity.Dialog_PromptText($"Prompt from {record.Time:HH:mm}: {record.Status}", record.Text));
            }
        }

        /// <summary>The "AI persona" section (issue #47): master toggle, content level, and the colony's Auto / Lock.</summary>
        static void DrawPersonas(Listing_Standard list)
        {
            list.GapLine();
            Text.Font = GameFont.Medium;
            list.Label("AI persona");
            Text.Font = GameFont.Small;
            list.CheckboxLabeled("Use AI personas", ref Settings.personasEnabled,
                "Your AI assistant speaks as one of ArchoLink's personas, picked from how your colony plays: its tech, " +
                "ideoligion, history and the way you use the AI. Undoing the AI's changes, switching ArchoLink features " +
                "off and some dark deeds can move a persona along its story. Off: a neutral voice and no persona letters. " +
                "Colony facts are always reported correctly, in any persona.");
            if (!Settings.personasEnabled) return;

            Rect row = list.GetRect(30f);
            float w = (row.width - 12f) / 4f;
            Widgets.Label(new Rect(row.x, row.y + 4f, w, row.height), "Content level");
            var levels = new[] { Personas.ContentLevel.Soft, Personas.ContentLevel.Dark, Personas.ContentLevel.Unhinged };
            for (int i = 0; i < levels.Length; i++)
            {
                Rect b = new Rect(row.x + (i + 1) * (w + 4f), row.y, w, row.height);
                bool on = Settings.personaContent == levels[i];
                if (Widgets.ButtonText(b, on ? $"[{levels[i]}]" : levels[i].ToString()))
                    Settings.personaContent = levels[i];
            }
            GUI.color = Color.gray;
            list.Label("Soft: no mockery of deaths or trauma. Dark: grim humour. Unhinged: the personas at their worst " +
                       "(still no slurs or real-world cruelty).");
            GUI.color = Color.white;

            var state = ArchoLinkGameComponent.Instance?.Personas;
            if (Current.ProgramState != ProgramState.Playing || state == null)
            {
                list.Label("Load a colony to see its persona and choose Auto or a locked persona.");
                return;
            }
            var active = state.ActiveDef;
            list.Label(active != null
                ? $"This colony: {active.Name} ({active.role}), stage {state.Core.Stage} ({state.ActiveStage?.label})."
                : "This colony has no persona yet.");
            string mode = state.Core.LockedTo == null ? "Auto (follows the colony)" : "Locked to " + Personas.PersonaLibrary.Named(state.Core.LockedTo)?.Name;
            if (list.ButtonTextLabeled("Persona mode", mode))
            {
                var options = new System.Collections.Generic.List<FloatMenuOption>
                {
                    new FloatMenuOption("Auto (follows the colony)", () => Personas.PersonaRuntime.SetLock(null)),
                };
                foreach (var def in Personas.PersonaLibrary.All)
                {
                    var d = def;
                    options.Add(new FloatMenuOption($"Lock to {d.Name} ({d.role})", () => Personas.PersonaRuntime.SetLock(d.defName)));
                }
                Find.WindowStack.Add(new FloatMenu(options));
            }
        }

        /// <summary>"Connected apps: Claude Code (5 min ago)", from the server's record of initialize calls.</summary>
        static string ConnectedAppsText(McpServer server)
        {
            if (server.Clients.Count == 0)
                return "No AI app has connected since RimWorld started.";
            var now = DateTime.UtcNow;
            string apps = string.Join(", ", server.Clients
                .OrderByDescending(c => c.Value)
                .Select(c => $"{c.Key} ({Ago(now - c.Value)})"));
            string last = server.LastRequestUtc.HasValue ? $" Last request {Ago(now - server.LastRequestUtc.Value)}." : "";
            return $"Apps connected since RimWorld started: {apps}.{last}";
        }

        static string Ago(TimeSpan t) =>
            t.TotalSeconds < 60 ? "just now" :
            t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes} min ago" :
            $"{(int)t.TotalHours} h ago";

        public static string ConnectCommand(int port, string key) =>
            $"claude mcp add --transport http --scope user archolink http://localhost:{port}/mcp --header \"Authorization: Bearer {key}\"";
    }

    /// <summary>Saved settings. ExposeData is how RimWorld reads and writes them to its config folder.</summary>
    public class ArchoLinkSettings : ModSettings
    {
        public const int DefaultPort = 7470;
        public int port = DefaultPort;

        /// <summary>When on, the take_screenshot tool is offered to connected AI assistants. Off by default.</summary>
        public bool archotechVision = false;

        /// <summary>Show a top-left message (or a letter for big changes) when an AI tool changes something. On by default.</summary>
        public bool notifyFromTools = true;

        /// <summary>Let the AI send messages and letters on purpose with notify_player. On by default.</summary>
        public bool notifyFromAI = true;

        /// <summary>
        /// The connection key AI apps must send (see Connect/ConnectionKey). Created on first run. Kept in the
        /// mod settings file in RimWorld's config folder, never in saves.
        /// </summary>
        public string accessToken = "";

        /// <summary>The key the player last copied, so the startup notice stops once they have the current one.</summary>
        public string acknowledgedToken = "";

        /// <summary>
        /// Send connected AI apps a notification for major events (raids, solar flares, colonists downed or
        /// killed) and keep them for get_recent_events (issue #32). On by default.
        /// </summary>
        public bool eventFeed = true;

        /// <summary>How many recent events get_recent_events keeps (in memory only).</summary>
        public int eventHistorySize = Events.EventFeed.DefaultHistorySize;

        /// <summary>The AI persona system (issues #41, #47). Off means a neutral voice and no persona letters.</summary>
        public bool personasEnabled = true;

        /// <summary>How dark personas may get. Soft by default.</summary>
        public Personas.ContentLevel personaContent = Personas.ContentLevel.Soft;

        /// <summary>
        /// "Always allow" for behavior-changing prompts (issue #49): no permission notice until the player
        /// revokes it. Off by default, so ArchoLink asks first.
        /// </summary>
        public bool alwaysAllowPrompts = false;

        public override void ExposeData()
        {
            Scribe_Values.Look(ref port, "port", DefaultPort);
            Scribe_Values.Look(ref archotechVision, "archotechVision", false);
            Scribe_Values.Look(ref notifyFromTools, "notifyFromTools", true);
            Scribe_Values.Look(ref notifyFromAI, "notifyFromAI", true);
            Scribe_Values.Look(ref accessToken, "accessToken", "");
            Scribe_Values.Look(ref acknowledgedToken, "acknowledgedToken", "");
            Scribe_Values.Look(ref eventFeed, "eventFeed", true);
            Scribe_Values.Look(ref eventHistorySize, "eventHistorySize", Events.EventFeed.DefaultHistorySize);
            Scribe_Values.Look(ref personasEnabled, "personasEnabled", true);
            Scribe_Values.Look(ref personaContent, "personaContent", Personas.ContentLevel.Soft);
            Scribe_Values.Look(ref alwaysAllowPrompts, "alwaysAllowPrompts", false);
        }
    }

    /// <summary>
    /// Classes marked [StaticConstructorOnStartup] get their static constructor run once
    /// all Defs are loaded. The MCP server starts here and keeps running until the game closes.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class ArchoLinkStartup
    {
        public static McpServer Server { get; private set; }
        public static string StartError { get; private set; }

        static ArchoLinkStartup()
        {
            try { MainThread.StartPump(); }
            catch (Exception e) { Log.Error($"[ArchoLink] Could not start the main-menu update hook: {e.Message}"); }

            int port = ArchoLinkMod.Settings?.port ?? ArchoLinkSettings.DefaultPort;
            McpServer server;
            try
            {
                server = new McpServer(port, message => Log.Warning(message))
                {
                    HealthInfo = () => new System.Text.Json.Nodes.JsonObject
                    {
                        ["colonyLoaded"] = Current.ProgramState == ProgramState.Playing,
                    },
                    AccessToken = () => Connect.ConnectionKey.Current,
                    OnUnauthorized = Connect.ConnectionKey.ReportRefused,
                    // Until boot runs after a load, the startup-phase reminder comes first (#48); then the persona line.
                    // The persona line only once the player allowed that briefing (#49).
                    ResultHeader = () => Identity.IdentityRuntime.Header ?? Identity.PromptPermission.Header(Personas.PersonaRuntime.Header),
                    OnToolCalled = Personas.PersonaSignals.ToolCalled,
                    Instructions = "ArchoLink connects you to a running RimWorld game. " +
                                   "Call archolink_boot first, and again whenever a colony is loaded: it runs the System Startup Phase, " +
                                   "telling you how to behave in this game, which ArchoLink persona to speak as, where your memories " +
                                   "for this save are and how to use them, and gives a short colony summary. " +
                                   "Tool results start with a persona line; when it changes, call archolink_boot again. " +
                                   "Call list_colonists to get colonist names and ids. " +
                                   "Every change a tool makes is logged and can be reverted with undo (and re-applied with redo); " +
                                   "get_change_log shows the history.",
                };
                ColonyTools.Register(server);
                ScreenshotTool.Register(server);
                WorkTools.Register(server);
                ChangeTools.Register(server);
                ColonistSearch.Register(server);
                NotifyTool.Register(server);
                PlayerContextTool.Register(server);
                Events.EventFeed.Register(server);
                Tools.Policies.PolicyTools.Register(server);
                ColonyDataTools.Register(server);
                Almanac.AlmanacTools.Register(server);
                Personas.PersonaTools.Register(server);
                Identity.IdentityTools.Register(server);
            }
            catch (Exception e)
            {
                // A programming mistake in a tool definition, not something the player can fix.
                StartError = $"a tool failed to register ({e.Message}). See the debug log.";
                Log.Error($"[ArchoLink] Could not set up the MCP tools: {e}");
                return;
            }

            try
            {
                server.Start();
                Server = server;
                Log.Message($"[ArchoLink] MCP server listening at {server.Url} (this PC only; AI apps need the connection key)");
                LongEventHandler.ExecuteWhenFinished(() => Connect.ConnectionKey.ShowStartupNoticeIfNeeded(port));
            }
            catch (Exception e)
            {
                StartError = $"could not use port {port} ({e.Message}). Pick another port below and restart.";
                Log.Error($"[ArchoLink] Could not start the MCP server on port {port}: {e.Message}");
            }
        }
    }
}
