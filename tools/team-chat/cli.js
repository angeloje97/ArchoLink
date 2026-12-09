"use strict";

const path = require("path");
const { loadRegistry, ValidationError } = require("./registry");
const { createChatStore } = require("./chat-store");

function printUsage() {
  console.log(`ArchoLink Team Chat CLI

Usage:
  scripts\\chat.bat [N]                          Show the last N messages (default 20)
  scripts\\chat.bat post [@target...] "msg" [#N] Post a message as @boss
  scripts\\chat.bat members                      List registered handles and aliases

Examples:
  scripts\\chat.bat
  scripts\\chat.bat 10
  scripts\\chat.bat post @bu "nice work"
  scripts\\chat.bat post @tu @fu "check #19" #19
`);
}

function parsePostArgs(args) {
  const to = [];
  const textParts = [];
  let issue;

  for (let i = 0; i < args.length; i += 1) {
    const arg = args[i];
    if (arg === "--issue" || arg === "-i") {
      if (i + 1 >= args.length) {
        throw new ValidationError(`Missing issue number after ${arg}.`);
      }
      issue = args[i + 1];
      i += 1;
      continue;
    }
    if (textParts.length === 0 && arg.startsWith("@")) {
      to.push(arg);
      continue;
    }
    if (/^#\d+$/.test(arg) && textParts.length > 0 && issue === undefined && i === args.length - 1) {
      issue = arg;
      continue;
    }
    textParts.push(arg);
  }

  return {
    to,
    text: textParts.join(" "),
    issue
  };
}

function formatMessageForTerminal(m) {
  const sender = m.from.replace(/^@/, "");
  const issuePart = m.issue ? ` (#${m.issue})` : "";
  const lines = String(m.text || "").split("\n");
  const body = lines.length > 1
    ? `${lines[0]}\n  ${lines.slice(1).join("\n  ")}`
    : lines[0];
  return `[${m.timestamp}] ${sender}${issuePart}: ${body}`;
}

function runCli(argv = process.argv.slice(2), { repoRoot = path.resolve(__dirname, "..", "..") } = {}) {
  const registry = loadRegistry();
  const store = createChatStore({ repoRoot, registry });

  const first = argv[0];
  if (!first || first === "read" || first === "last" || /^\d+$/.test(first)) {
    let limit = 20;
    if (first && /^\d+$/.test(first)) {
      limit = Number(first);
    } else if ((first === "read" || first === "last") && argv[1]) {
      if (!/^\d+$/.test(argv[1])) {
        throw new ValidationError(`Expected a positive integer after "${first}", got "${argv[1]}".`);
      }
      limit = Number(argv[1]);
    }
    if (!Number.isInteger(limit) || limit <= 0) {
      throw new ValidationError(`Message count must be a positive integer, got "${limit}".`);
    }

    const result = store.readChat({ limit });
    if (result.messages.length === 0) {
      console.log("No team chat messages yet.");
      return 0;
    }
    console.log(result.messages.map(formatMessageForTerminal).join("\n\n"));
    return 0;
  }

  if (first === "post") {
    const parsed = parsePostArgs(argv.slice(1));
    const posted = store.postMessage({
      from: "@boss",
      to: parsed.to,
      text: parsed.text,
      issue: parsed.issue
    });
    const issuePart = posted.issue ? ` · #${posted.issue}` : "";
    console.log(`Posted: ${posted.timestamp} · ${posted.from} → ${posted.to.join(", ")}${issuePart}`);
    return 0;
  }

  if (first === "members") {
    for (const m of registry.listMembers()) {
      const aliases = m.aliases.length > 0 ? ` (${m.aliases.join(", ")})` : "";
      console.log(`${m.handle}${aliases} — ${m.displayName}: ${m.role}`);
    }
    return 0;
  }

  if (first === "help" || first === "--help" || first === "-h") {
    printUsage();
    return 0;
  }

  throw new ValidationError(`Unknown command "${first}". Run "scripts\\chat.bat --help" for usage.`);
}

if (require.main === module) {
  try {
    const code = runCli();
    process.exitCode = code;
  } catch (err) {
    console.error(`Error: ${err.message}`);
    process.exitCode = 1;
  }
}

module.exports = {
  parsePostArgs,
  runCli
};
