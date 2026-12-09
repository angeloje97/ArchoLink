namespace ArchoLink.Connect
{
    /// <summary>
    /// The "Copy setup prompt" text (issue #12): a prompt the player pastes into any AI app (Claude desktop,
    /// ChatGPT, Codex...) so the AI can walk them through connecting to ArchoLink. It is written for the AI,
    /// which knows nothing about ArchoLink or the player's PC, and is built from the live server address
    /// when copied. It must never contain paths or names from one particular machine.
    /// </summary>
    public static class SetupPrompt
    {
        public static string Build(int port)
        {
            string url = $"http://localhost:{port}/mcp";
            string health = $"http://localhost:{port}/health";
            return
$@"Please help me connect you to ArchoLink, a mod for the game RimWorld that I'm running on this computer. ArchoLink runs an MCP server inside the game so you can see and manage my colony (colonists, work priorities, policies, and more).

Server details:
- MCP server URL: {url}
- Transport: Streamable HTTP (JSON-RPC over HTTP POST). No authentication. It only accepts connections from this computer (localhost).
- It runs only while RimWorld is open with the ArchoLink mod enabled.

How I'd like you to help:
1. Work out my setup before giving any steps. Ask me which app I'm talking to you in (and whether it's the desktop app, a web page, or a terminal tool), my operating system, and how the app was installed (standard installer, Microsoft Store / packaged install, or something else). If you already know any of this, say what you assume and let me correct you.
2. Pick the best way to connect that my app supports, in this order:
   a. Native support for local or HTTP MCP servers: add a server named ""archolink"" pointing at {url}.
   b. A plugin or extension the app can install. Example for the Claude desktop app: make me a plugin zip containing .claude-plugin/plugin.json (name ""archolink"") and .mcp.json that starts ""npx -y mcp-remote {url}""; I upload it under Settings > Plugins > Add > Upload plugin. (The ArchoLink mod settings can also save this file for me.)
   c. If the app can only launch local command-based (stdio) MCP servers, bridge with: npx -y mcp-remote {url}. This needs Node.js 20.18 or newer.
3. Give me the steps one at a time and wait for me to confirm each one.

Please be careful with my computer:
- Don't scan my system, ask for admin or elevated permissions, or run commands you don't already have permission to run. I'll make any changes myself if you give me exact steps.
- When you need something you can't see (my OS or app version, where a config file is and what's in it, whether Node.js is installed), ask me and tell me exactly how to find it. For example: ""Open Settings > About and tell me the version"", or ""Press Win+R, type %APPDATA%, and tell me whether you see a Claude folder"".
- This setup never needs passwords, API keys, tokens or account details. Don't ask for any.
- Don't assume config file locations from one machine. They differ by OS and install type: for example, a Microsoft Store / packaged install on Windows keeps its config in a different folder than the standard installer. Tell me how to find the right one for my setup.

Known pitfalls:
- ""Custom connector"" or remote-URL options in some apps connect from the company's cloud servers, not from my computer, so they can't reach localhost. Avoid them for ArchoLink; use one of the local options above.
- Most apps only load the list of tools when they start. After connecting, or after the mod is updated, I must fully quit the app (including from the system tray or menu bar) and open it again.
- RimWorld must already be running with the mod loaded (ideally with a colony loaded) when the app starts, or it won't find the server.
- Before suggesting mcp-remote, ask me to run ""node --version"". If Node.js is missing or older than 20.18, tell me how to install the LTS version from nodejs.org, then restart the app.
- If port {port} is already in use or blocked, I can pick another port in RimWorld under Options > Mod settings > ArchoLink and restart RimWorld; then I'll copy this prompt again so the URL matches. A localhost-only server normally doesn't need a firewall exception.

Check that it works: once connected, call the list_colonists tool and tell me who is in my colony. If it fails, go through this with me:
- Is RimWorld running with ArchoLink enabled, and is a colony loaded?
- Does the mod settings page (Options > Mod settings > ArchoLink) say the server is running on port {port}?
- Optional: opening {health} in a web browser should show ""status"": ""ok"". If it doesn't load, the server isn't running on that port.
- Did I fully restart the app after connecting, with RimWorld already running?
- For mcp-remote: is Node.js 20.18 or newer?

Disconnecting later: removing the plugin, the config entry, or the bridge command disconnects you. That doesn't affect my RimWorld saves.

How to play together: I'd like to use your live voice conversation mode while I play, so I can talk to you without leaving the game. Tell me where to find voice mode in my app. If you aren't sure for my app or version, say so and tell me how to check rather than guessing. In voice mode, keep spoken replies short and focused on the game.";
        }
    }
}
