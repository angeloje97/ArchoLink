using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;
using RimWorld;
using Verse;

namespace ArchoLink.Connect
{
    /// <summary>
    /// One collapsible "how to connect app X" section on the mod settings page.
    /// To support a new app (Codex, VS Code agents, ...), write a Draw method and add an entry to <see cref="ConnectGuides.All"/>.
    /// </summary>
    public class ConnectGuide
    {
        public string Title;
        /// <summary>Draws the steps. Gets the listing to draw into and the port the server is configured for.</summary>
        public Action<Listing_Standard, int> Draw;
    }

    /// <summary>
    /// Draws the per-app tutorials. RimWorld's settings UI is "immediate mode" (IMGUI): the whole page is
    /// redrawn every frame from code, so "expanded" is just a flag we check while drawing.
    /// </summary>
    public static class ConnectGuides
    {
        public static readonly List<ConnectGuide> All = new List<ConnectGuide>
        {
            new ConnectGuide { Title = "Claude desktop app (Chat and Code tabs)", Draw = DrawClaudeDesktop },
            // Add more apps here (e.g. Codex, VS Code agents): a title and a Draw method below.
            new ConnectGuide { Title = "Other apps (ChatGPT, Codex, VS Code, ...)", Draw = DrawOtherApps },
        };

        // Which sections are open. Kept for the game session only; everything starts collapsed.
        static readonly HashSet<string> expanded = new HashSet<string>();

        public static void DrawAll(Listing_Standard list, int port)
        {
            foreach (var guide in All)
            {
                bool open = expanded.Contains(guide.Title);
                if (Header(list, guide.Title, open))
                {
                    if (open) expanded.Remove(guide.Title);
                    else expanded.Add(guide.Title);
                    open = !open;
                }
                if (open)
                {
                    list.Gap(4f);
                    guide.Draw(list, port);
                    list.Gap();
                }
            }
        }

        /// <summary>A clickable row with an expand/collapse arrow. Returns true on the frame it was clicked.</summary>
        static bool Header(Listing_Standard list, string title, bool open)
        {
            Rect row = list.GetRect(30f);
            Widgets.DrawOptionBackground(row, open);
            Rect arrow = new Rect(row.x + 6f, row.y + (row.height - 18f) / 2f, 18f, 18f);
            GUI.DrawTexture(arrow, open ? TexButton.Collapse : TexButton.Reveal);
            var anchor = Text.Anchor;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(arrow.xMax + 8f, row.y, row.width - arrow.xMax - 8f, row.height), title);
            Text.Anchor = anchor;
            list.Gap(2f);
            return Widgets.ButtonInvisible(row);
        }

        static void SubHeading(Listing_Standard list, string text)
        {
            list.Gap(6f);
            Text.Font = GameFont.Medium;
            list.Label(text);
            Text.Font = GameFont.Small;
        }

        static void CopyButton(Listing_Standard list, string label, string text, string what, bool containsKey = false)
        {
            if (list.ButtonText(label))
            {
                GUIUtility.systemCopyBuffer = text;
                if (containsKey) ConnectionKey.MarkCopied();
                Messages.Message($"Copied {what} to the clipboard.", MessageTypeDefOf.NeutralEvent, historical: false);
            }
        }

        // ---------------------------------------------------------------- Claude desktop app

        static void DrawClaudeDesktop(Listing_Standard list, int port)
        {
            list.Label("The Claude desktop app can't reach RimWorld directly: its connectors are called from Anthropic's " +
                       "servers, which can't see your PC. A plugin fixes that. It tells the app to start a small helper " +
                       "program (mcp-remote) on your PC, and that helper talks to RimWorld. The helper needs Node.js.");
            list.Gap(4f);
            list.Label("0. Install Node.js (the LTS version) if you haven't. Restart the Claude app afterwards.");
            if (list.ButtonText("Open nodejs.org"))
                Application.OpenURL("https://nodejs.org/");

            SubHeading(list, "Chat tab: add the ArchoLink plugin");
            list.Label("Get the plugin file in one of two ways:");
            list.Gap(4f);
            list.Label("A. Let ArchoLink make it. This saves archolink-plugin.zip, set up for this port and your connection key, to your Desktop:");
            if (list.ButtonText("Save plugin file"))
                SavePluginFile(port);
            list.Gap(4f);
            list.Label("B. Or ask Claude to make it. Copy this prompt, paste it into a new chat, and send it:");
            string prompt = PluginPrompt(port, ConnectionKey.Current);
            CopyButton(list, "Copy prompt for Claude", prompt, "the plugin prompt", containsKey: true);
            list.Label("   Claude replies with the plugin file. Press its upload/install button if it shows one, " +
                       "or download the file and use the steps below.");
            list.Gap(4f);
            list.Label("Then add the file: Settings > Plugins > Browse plugins > Add > Upload plugin, and pick the zip.");
            list.Gap(4f);
            list.Label("To use it: start RimWorld and load a colony, then start a new chat. Ask something like " +
                       "\"List my colonists and their work priorities.\" If Claude can't see ArchoLink, RimWorld " +
                       "probably wasn't running when the chat started: start another new chat.");

            SubHeading(list, "Code tab");
            list.Label("If you added the plugin above, the Code tab already has ArchoLink: nothing else to do. " +
                       "Without the plugin, run this once in a terminal (PowerShell). It also works for Claude Code in a terminal:");
            string command = ArchoLinkMod.ConnectCommand(port, ConnectionKey.Current);
            list.TextEntry(ArchoLinkMod.ConnectCommand(port, ConnectionKey.Masked(ConnectionKey.Current)));
            CopyButton(list, "Copy command", command, "the connect command (with your key)", containsKey: true);
            list.Label("Already added ArchoLink before it had a key? Run \"claude mcp remove --scope user archolink\" first, then the command above.");
            list.Label("Use one route or the other, not both, or Claude sees every tool twice.");
            list.Label("Check it in a Code session by typing /mcp: \"archolink\" should be listed as connected.");

            list.Gap(4f);
            list.Label("Tip: talk to Claude with voice mode while you play, so you don't have to leave the game to type.");
            list.Gap(4f);
            list.Label("Changed the port or made a new connection key? Make a new plugin file and upload it again " +
                       "(replace the old one), or run the command again.");
        }

        // ---------------------------------------------------------------- Any other app

        static void DrawOtherApps(Listing_Standard list, int port)
        {
            list.Label("Any app that can use a local MCP server can connect. The easiest way: press \"Copy setup prompt\" " +
                       "under \"Connect any AI app\" above, paste it into the app, and follow along. The AI works out your " +
                       "setup and walks you through it.");
            list.Gap(4f);
            list.Label($"Doing it yourself: add an MCP server named \"archolink\" with the URL http://localhost:{port}/mcp " +
                       "(Streamable HTTP) and the header \"Authorization: Bearer <your connection key>\" (copy the key at the " +
                       "top of this page). If the app can only start command-based servers, use " +
                       $"npx -y mcp-remote http://localhost:{port}/mcp --header \"Authorization:${{AUTH_HEADER}}\" with the " +
                       "environment variable AUTH_HEADER set to \"Bearer <your key>\" (needs Node.js 20.18 or newer).");
            list.Gap(4f);
            list.Label("Avoid \"custom connector\" or remote URL options that run in the company's cloud: they can't reach your PC. " +
                       "Start RimWorld first, then fully restart the app so it loads ArchoLink's tools.");
        }

        /// <summary>
        /// The plugin's server entry. mcp-remote sends the key as a header. The header is written as
        /// "Authorization:${AUTH_HEADER}" (no space) with the value in env, because the Claude app on Windows
        /// breaks command arguments that contain spaces.
        /// </summary>
        public static string PluginMcpJson(int port, string key) =>
            "{\n" +
            "  \"mcpServers\": {\n" +
            "    \"archolink\": {\n" +
            "      \"command\": \"npx\",\n" +
            $"      \"args\": [\"-y\", \"mcp-remote\", \"http://localhost:{port}/mcp\", \"--header\", \"Authorization:${{AUTH_HEADER}}\"],\n" +
            $"      \"env\": {{ \"AUTH_HEADER\": \"Bearer {key}\" }}\n" +
            "    }\n" +
            "  }\n" +
            "}\n";

        public static string PluginManifestJson(int port) =>
            "{\n" +
            "  \"name\": \"archolink\",\n" +
            "  \"version\": \"0.1.0\",\n" +
            $"  \"description\": \"Connects Claude to a running RimWorld game through the ArchoLink mod's MCP server on port {port}.\"\n" +
            "}\n";

        static string PluginPrompt(int port, string key) =>
            "Please make me a Claude plugin file I can upload, for my local RimWorld MCP server (the ArchoLink mod). " +
            "Name the plugin \"archolink\". It needs exactly two files (the AUTH_HEADER value is my private connection " +
            "key: copy it exactly and don't repeat it anywhere else):\n\n" +
            ".claude-plugin/plugin.json:\n" + PluginManifestJson(port) + "\n" +
            ".mcp.json:\n" + PluginMcpJson(port, key) + "\n" +
            "Package them as a zip named archolink-plugin.zip (paths with forward slashes, .claude-plugin at the top level) " +
            "and give me the file.";

        /// <summary>Writes the plugin as a zip (a plugin upload is just a zip of the plugin folder) and shows it in Explorer.</summary>
        static void SavePluginFile(int port)
        {
            try
            {
                string folder = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                    folder = GenFilePaths.SaveDataFolderPath;
                string path = Path.Combine(folder, "archolink-plugin.zip");

                using (var file = new FileStream(path, FileMode.Create, FileAccess.Write))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                {
                    WriteEntry(zip, ".claude-plugin/plugin.json", PluginManifestJson(port));
                    WriteEntry(zip, ".mcp.json", PluginMcpJson(port, ConnectionKey.Current));
                }
                ConnectionKey.MarkCopied();

                Messages.Message($"Saved the plugin file to {path}", MessageTypeDefOf.PositiveEvent, historical: false);
                try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\""); }
                catch { /* Not on Windows, or Explorer unavailable: the message above still says where it is. */ }
            }
            catch (Exception e)
            {
                Messages.Message($"Could not save the plugin file: {e.Message}", MessageTypeDefOf.RejectInput, historical: false);
                Log.Warning($"[ArchoLink] Could not save the plugin file: {e}");
            }
        }

        static void WriteEntry(ZipArchive zip, string name, string content)
        {
            var entry = zip.CreateEntry(name);
            using (var stream = entry.Open())
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(content);
                stream.Write(bytes, 0, bytes.Length);
            }
        }
    }
}
