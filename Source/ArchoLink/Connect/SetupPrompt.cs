namespace ArchoLink.Connect
{
    /// <summary>
    /// The "Copy setup prompt" text (issue #12): a prompt the player pastes into any AI app (Claude desktop,
    /// ChatGPT, Codex...) so the AI can walk them through connecting to ArchoLink. It is written for the AI,
    /// which knows nothing about ArchoLink or the player's PC, and is built from the live server address
    /// when copied. It must never contain paths or names from one particular machine.
    /// It carries the connection key (issue #5) and tells the AI how to add it for each kind of app, so the
    /// player only has to paste it.
    /// </summary>
    public static class SetupPrompt
    {
        public static string Build(int port, string key)
        {
            string url = $"http://localhost:{port}/mcp";
            string health = $"http://localhost:{port}/health";
            string header = $"Authorization: Bearer {key}";
            return
$@"Please help me connect you to ArchoLink, a mod for the game RimWorld that I'm running on this computer. ArchoLink runs an MCP server inside the game so you can see and manage my colony (colonists, work priorities, policies, and more).

Server details:
- MCP server URL: {url}
- Transport: Streamable HTTP (JSON-RPC over HTTP POST). It only accepts connections from this computer (localhost).
- Connection key (required): every request must send the HTTP header ""{header}"". Without it the server refuses the connection (HTTP 401). This key is private to me and this computer: put it only in my app's MCP settings for ArchoLink, and don't repeat it back to me or send it anywhere else.
- It runs only while RimWorld is open with the ArchoLink mod enabled.

How I'd like you to help:
1. Work out my setup before giving any steps. Ask me which app I'm talking to you in (and whether it's the desktop app, a web page, or a terminal tool), my operating system, and how the app was installed (standard installer, Microsoft Store / packaged install, or something else). If you already know any of this, say what you assume and let me correct you.
2. Pick the best way to connect that my app supports, in this order:
   a. Native support for local or HTTP MCP servers: add a server named ""archolink"" pointing at {url}, with the header ""{header}"".
   b. A plugin or extension the app can install. Example for the Claude desktop app: make me a plugin zip containing .claude-plugin/plugin.json (name ""archolink"") and .mcp.json that runs ""npx"" with args [""-y"", ""mcp-remote"", ""{url}"", ""--header"", ""Authorization:${{AUTH_HEADER}}""] and env {{ ""AUTH_HEADER"": ""Bearer {key}"" }}; I upload it under Settings > Plugins > Add > Upload plugin. (The ArchoLink mod settings can also save this file for me, with the key already in it.)
   c. If the app can only launch local command-based (stdio) MCP servers, bridge with mcp-remote the same way: command npx, args -y mcp-remote {url} --header ""Authorization:${{AUTH_HEADER}}"", and the environment variable AUTH_HEADER set to ""Bearer {key}"" in the server's env settings. (Writing the header as ""Authorization:${{AUTH_HEADER}}"" with no space avoids a Windows bug that breaks arguments containing spaces.) This needs Node.js 20.18 or newer.
3. If you can edit your own MCP settings (for example you're a coding agent with file or terminal access), make the change yourself, show me exactly what you changed, and tell me to restart you. Otherwise give me the steps one at a time and wait for me to confirm each one.

How to add the key in common apps (check your own app's current docs if you're unsure; these change):
- Claude Code: claude mcp add --transport http --scope user archolink {url} --header ""{header}""
- Codex (config.toml): a [mcp_servers.archolink] table with url = ""{url}"" and http_headers = {{ ""Authorization"" = ""Bearer {key}"" }}
- Antigravity (mcp_config.json): an ""archolink"" entry under mcpServers with ""serverUrl"": ""{url}"" and ""headers"": {{ ""Authorization"": ""Bearer {key}"" }}
- If ""archolink"" is already set up without the key (or with an old key), update that entry instead of adding a second one.

Please be careful with my computer:
- Don't scan my system, ask for admin or elevated permissions, or run commands you don't already have permission to run. I'll make any changes myself if you give me exact steps.
- When you need something you can't see (my OS or app version, where a config file is and what's in it, whether Node.js is installed), ask me and tell me exactly how to find it. For example: ""Open Settings > About and tell me the version"", or ""Press Win+R, type %APPDATA%, and tell me whether you see a Claude folder"".
- This setup needs only the connection key above. Never ask for passwords, API keys, account details or any other secret.
- Don't assume config file locations from one machine. They differ by OS and install type: for example, a Microsoft Store / packaged install on Windows keeps its config in a different folder than the standard installer. Tell me how to find the right one for my setup.

Known pitfalls:
- ""Custom connector"" or remote-URL options in some apps connect from the company's cloud servers, not from my computer, so they can't reach localhost. Avoid them for ArchoLink; use one of the local options above.
- Most apps only load the list of tools when they start. After connecting, or after the mod is updated, I must fully quit the app (including from the system tray or menu bar) and open it again.
- RimWorld must already be running with the mod loaded (ideally with a colony loaded) when the app starts, or it won't find the server.
- Before suggesting mcp-remote, ask me to run ""node --version"". If Node.js is missing or older than 20.18, tell me how to install the LTS version from nodejs.org, then restart the app.
- If port {port} is already in use or blocked, I can pick another port in RimWorld under Options > Mod settings > ArchoLink and restart RimWorld; then I'll copy this prompt again so the URL matches. A localhost-only server normally doesn't need a firewall exception.
- If the connection is refused with HTTP 401, or RimWorld shows ""ArchoLink: connection refused"", the key is missing or out of date (I may have made a new key). I'll copy a fresh setup prompt from the mod settings and you update the header.
- Don't set up OAuth or a login for ArchoLink even if the app offers it: the key header is all it needs.

Check that it works: once connected, call the list_colonists tool and tell me who is in my colony. If it fails, go through this with me:
- Is RimWorld running with ArchoLink enabled, and is a colony loaded?
- Does the mod settings page (Options > Mod settings > ArchoLink) say the server is running on port {port}?
- Optional: opening {health} in a web browser should show ""status"": ""ok"". If it doesn't load, the server isn't running on that port.
- Did I fully restart the app after connecting, with RimWorld already running?
- For mcp-remote: is Node.js 20.18 or newer?
- Is the connection key header set exactly as above, with ""Bearer "" before the key?

Disconnecting later: removing the plugin, the config entry, or the bridge command disconnects you. That doesn't affect my RimWorld saves.

How to play together: I'd like to use your live voice conversation mode while I play, so I can talk to you without leaving the game. Tell me where to find voice mode in my app. If you aren't sure for my app or version, say so and tell me how to check rather than guessing. In voice mode, keep spoken replies short and focused on the game.";
        }
    }
}
