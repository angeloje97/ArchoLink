"use strict";

const path = require("path");
const readline = require("readline");
const { loadRegistry, ValidationError } = require("./registry");
const { createChatStore } = require("./chat-store");

const SUPPORTED_PROTOCOL_VERSIONS = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];
const SERVER_INFO = { name: "archolink-team-chat", version: "0.1.0" };

function parseRepoRoot(argv) {
  for (let i = 0; i < argv.length; i += 1) {
    if (argv[i] === "--repo" && argv[i + 1]) {
      return path.resolve(argv[i + 1]);
    }
    if (argv[i].startsWith("--repo=")) {
      return path.resolve(argv[i].slice("--repo=".length));
    }
  }
  if (process.env.ARCHOLINK_REPO) {
    return path.resolve(process.env.ARCHOLINK_REPO);
  }
  return path.resolve(__dirname, "..", "..");
}

function buildTools(registry, store) {
  return [
    {
      name: "post_message",
      description:
        "Append a timestamped message to .team/chat.jsonl and re-render .team/chat.md. Validates `from` and handles in `to` and unquoted `@mentions` in `text` against members.json, expanding aliases (e.g. @tu -> @teenage-ultron). Handles inside backticks or quotes are ignored as mentions, and the sender's own handle is never added as a recipient. Extra `to` handles not already mentioned in `text` are prefixed so the log always shows recipients. Creates .team/chat.jsonl and .team/chat.md on first post.",
      inputSchema: {
        type: "object",
        properties: {
          from: {
            type: "string",
            description: "Sender handle or alias (e.g. \"@friendly-ultron\" or \"fu\"). Cannot be \"@all\"."
          },
          to: {
            type: "array",
            items: { type: "string" },
            description: "Optional extra recipient handle(s), aliases, or \"all\" (e.g. [\"@baby-ultron\"]). Any handle not already @mentioned in text is prefixed to text. Sender's own handle is never added."
          },
          text: {
            type: "string",
            description: "Plain-text message body (no HTML). Any @mentions inside text are also validated and expanded."
          },
          issue: {
            type: "integer",
            minimum: 1,
            description: "Optional GitHub issue number related to the message (e.g. 19)."
          }
        },
        required: ["from", "text"],
        additionalProperties: false
      },
      annotations: {
        readOnlyHint: false
      },
      handler: (args) => {
        const result = store.postMessage({
          from: args.from,
          to: args.to,
          text: args.text,
          issue: args.issue
        });
        return {
          status: "posted",
          timestamp: result.timestamp,
          from: result.from,
          to: result.to,
          issue: result.issue,
          text: result.text
        };
      }
    },
    {
      name: "read_chat",
      description:
        "Read messages from .team/chat.jsonl, ordered oldest-to-newest (newest last). When `for` is provided, filters to messages addressed to that handle, mentioning it in text, or sent to `@all`, skipping messages sent by `for` itself, and updates that member's last-read marker in .team/state.json. `since` accepts \"last\" (requires `for`) or a timestamp (`YYYY-MM-DD`, `YYYY-MM-DD HH:mm`, or ISO-8601, inclusive). `limit` returns at most the newest N matching messages (all matching messages when omitted).",
      inputSchema: {
        type: "object",
        properties: {
          for: {
            type: "string",
            description: "Optional member handle or alias (e.g. \"@teenage-ultron\" or \"tu\"). Filters to messages for/mentioning that member or `@all`, and updates their last-read marker."
          },
          since: {
            type: "string",
            description: "Optional cutoff: \"last\" (requires `for`) or a timestamp like \"2026-12-08 22:30\" or ISO-8601."
          },
          limit: {
            type: "integer",
            minimum: 1,
            description: "Optional maximum number of newest matching messages to return. Returns all matching messages when omitted."
          }
        },
        additionalProperties: false
      },
      annotations: {
        readOnlyHint: true
      },
      handler: (args) =>
        store.readChat({
          forMember: args.for,
          since: args.since,
          limit: args.limit
        })
    },
    {
      name: "unread",
      description:
        "Return messages in .team/chat.jsonl addressed to `for`, mentioning `for`, or sent to `@all` (excluding messages sent by `for` itself) since that member's last `read_chat` or `unread` call, ordered newest last, and advance that member's last-read marker in .team/state.json.",
      inputSchema: {
        type: "object",
        properties: {
          for: {
            type: "string",
            description: "Member handle or alias (e.g. \"@baby-ultron\" or \"bu\")."
          }
        },
        required: ["for"],
        additionalProperties: false
      },
      annotations: {
        readOnlyHint: true
      },
      handler: (args) => store.unread({ forMember: args.for })
    },
    {
      name: "list_members",
      description:
        "Return the registered team chat members from tools/team-chat/members.json, including each member's canonical handle, displayName, role, aliases, and whether they can post.",
      inputSchema: {
        type: "object",
        properties: {},
        additionalProperties: false
      },
      annotations: {
        readOnlyHint: true
      },
      handler: () => ({
        members: registry.listMembers()
      })
    }
  ];
}

function createMcpHandler({ repoRoot, membersPath } = {}) {
  const resolvedRoot = repoRoot || path.resolve(__dirname, "..", "..");
  const registry = loadRegistry(membersPath);
  const store = createChatStore({ repoRoot: resolvedRoot, registry });
  const tools = buildTools(registry, store);
  const toolMap = new Map(tools.map((t) => [t.name, t]));

  function handleMessage(msg) {
    if (!msg || typeof msg !== "object" || msg.jsonrpc !== "2.0") {
      return {
        jsonrpc: "2.0",
        id: msg && msg.id !== undefined ? msg.id : null,
        error: { code: -32600, message: "Invalid Request" }
      };
    }

    const hasId = msg.id !== undefined && msg.id !== null;
    const method = msg.method;
    const params = msg.params && typeof msg.params === "object" ? msg.params : {};

    if (!method || typeof method !== "string") {
      return hasId
        ? { jsonrpc: "2.0", id: msg.id, error: { code: -32600, message: "Invalid Request" } }
        : null;
    }

    if (method === "notifications/initialized" || method.startsWith("notifications/")) {
      return null;
    }

    if (method === "initialize") {
      const requested = typeof params.protocolVersion === "string" ? params.protocolVersion : null;
      const protocolVersion =
        requested && SUPPORTED_PROTOCOL_VERSIONS.includes(requested)
          ? requested
          : SUPPORTED_PROTOCOL_VERSIONS[0];
      return {
        jsonrpc: "2.0",
        id: msg.id,
        result: {
          protocolVersion,
          capabilities: {
            tools: {}
          },
          serverInfo: SERVER_INFO,
          instructions:
            "ArchoLink local team chat stored in .team/chat.md. Call list_members for valid handles, unread(for) at the start of work, and post_message to leave notes for teammates."
        }
      };
    }

    if (method === "ping") {
      return { jsonrpc: "2.0", id: msg.id, result: {} };
    }

    if (method === "tools/list") {
      return {
        jsonrpc: "2.0",
        id: msg.id,
        result: {
          tools: tools.map((t) => ({
            name: t.name,
            description: t.description,
            inputSchema: t.inputSchema,
            annotations: t.annotations
          }))
        }
      };
    }

    if (method === "tools/call") {
      const toolName = params.name;
      const tool = toolMap.get(toolName);
      if (!tool) {
        return {
          jsonrpc: "2.0",
          id: msg.id,
          error: { code: -32602, message: `Unknown tool: ${toolName}` }
        };
      }

      try {
        const args = params.arguments && typeof params.arguments === "object" ? params.arguments : {};
        const output = tool.handler(args);
        return {
          jsonrpc: "2.0",
          id: msg.id,
          result: {
            content: [{ type: "text", text: JSON.stringify(output, null, 2) }]
          }
        };
      } catch (err) {
        if (err instanceof ValidationError) {
          return {
            jsonrpc: "2.0",
            id: msg.id,
            result: {
              isError: true,
              content: [{ type: "text", text: err.message }]
            }
          };
        }
        return {
          jsonrpc: "2.0",
          id: msg.id,
          result: {
            isError: true,
            content: [{ type: "text", text: `Internal error: ${err.message}` }]
          }
        };
      }
    }

    if (!hasId) {
      return null;
    }

    return {
      jsonrpc: "2.0",
      id: msg.id,
      error: { code: -32601, message: `Method not found: ${method}` }
    };
  }

  return { handleMessage, registry, store, tools };
}

function startStdioServer(argv = process.argv.slice(2)) {
  const repoRoot = parseRepoRoot(argv);
  const { handleMessage } = createMcpHandler({ repoRoot });

  const rl = readline.createInterface({
    input: process.stdin,
    crlfDelay: Infinity
  });

  rl.on("line", (line) => {
    const trimmed = line.trim();
    if (!trimmed) {
      return;
    }
    let parsed;
    try {
      parsed = JSON.parse(trimmed);
    } catch {
      const errResp = {
        jsonrpc: "2.0",
        id: null,
        error: { code: -32700, message: "Parse error" }
      };
      process.stdout.write(`${JSON.stringify(errResp)}\n`);
      return;
    }

    const response = handleMessage(parsed);
    if (response) {
      process.stdout.write(`${JSON.stringify(response)}\n`);
    }
  });
}

if (require.main === module) {
  startStdioServer();
}

module.exports = {
  createMcpHandler,
  parseRepoRoot,
  startStdioServer
};
