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

        string portBuffer;

        // The page can be taller than the window once tutorials are open, so it sits in a scroll view.
        // IMGUI needs the content height up front; we use the height measured on the previous frame.
        Vector2 scrollPosition;
        float contentHeight = 1200f;

        public ArchoLinkMod(ModContentPack content) : base(content)
        {
            Settings = GetSettings<ArchoLinkSettings>();
        }

        public override string SettingsCategory() => "ArchoLink";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            Rect viewRect = new Rect(0f, 0f, inRect.width - 16f, Mathf.Max(contentHeight, inRect.height));
            Widgets.BeginScrollView(inRect, ref scrollPosition, viewRect);
            var list = new Listing_Standard();
            list.Begin(viewRect);

            // Server status
            Text.Font = GameFont.Medium;
            list.Label("MCP server");
            Text.Font = GameFont.Small;
            McpServer server = ArchoLinkStartup.Server;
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
                       "a local MCP server). It tells the AI how to connect to ArchoLink and walks you through it step by step.");
            int promptPort = server?.Port ?? Settings.port;
            if (list.ButtonText("Copy setup prompt"))
            {
                GUIUtility.systemCopyBuffer = Connect.SetupPrompt.Build(promptPort);
                Messages.Message("Setup prompt copied. Paste it into your AI app.", MessageTypeDefOf.NeutralEvent, historical: false);
            }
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

        public static string ConnectCommand(int port) =>
            $"claude mcp add --transport http --scope user archolink http://localhost:{port}/mcp";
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

        public override void ExposeData()
        {
            Scribe_Values.Look(ref port, "port", DefaultPort);
            Scribe_Values.Look(ref archotechVision, "archotechVision", false);
            Scribe_Values.Look(ref notifyFromTools, "notifyFromTools", true);
            Scribe_Values.Look(ref notifyFromAI, "notifyFromAI", true);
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
                    Instructions = "ArchoLink connects you to a running RimWorld game. " +
                                   "Call list_colonists first to get colonist names and ids. " +
                                   "Every change a tool makes is logged and can be reverted with undo (and re-applied with redo); " +
                                   "get_change_log shows the history.",
                };
                ColonyTools.Register(server);
                ScreenshotTool.Register(server);
                WorkTools.Register(server);
                ChangeTools.Register(server);
                ColonistSearch.Register(server);
                NotifyTool.Register(server);
                Tools.Policies.PolicyTools.Register(server);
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
                Log.Message($"[ArchoLink] MCP server listening at {server.Url}");
            }
            catch (Exception e)
            {
                StartError = $"could not use port {port} ({e.Message}). Pick another port below and restart.";
                Log.Error($"[ArchoLink] Could not start the MCP server on port {port}: {e.Message}");
            }
        }
    }
}
