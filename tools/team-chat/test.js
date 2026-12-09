"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const { spawnSync } = require("node:child_process");

const { loadRegistry, ValidationError } = require("./registry");
const { createChatStore } = require("./chat-store");
const { createMcpHandler } = require("./index");
const { runCli } = require("./cli");

function makeTempRepo() {
  return fs.mkdtempSync(path.join(os.tmpdir(), "archolink-team-chat-test-"));
}

test("Section 1 & 2: creates .team/chat.md on first post, expands aliases, rejects unknown handles without writing", () => {
  const repoRoot = makeTempRepo();
  try {
    const registry = loadRegistry();
    const fixedDate = new Date(2026, 11, 8, 22, 30, 0);
    const store = createChatStore({ repoRoot, registry, nowFn: () => fixedDate });

    // Reading before .team exists returns empty and does not create .team/
    const empty = store.readChat();
    assert.equal(empty.count, 0);
    assert.deepEqual(empty.messages, []);
    assert.equal(fs.existsSync(path.join(repoRoot, ".team")), false);

    // Unknown recipient fails and writes nothing
    assert.throws(
      () => store.postMessage({ from: "@fu", to: ["@nobody"], text: "hi" }),
      (err) => err instanceof ValidationError && err.message.includes("Valid handles:")
    );
    assert.equal(fs.existsSync(store.chatPath), false);

    // Unknown @mention in text fails and writes nothing
    assert.throws(
      () => store.postMessage({ from: "@fu", to: ["@bu"], text: "ping @teenage-ultorn" }),
      (err) => err instanceof ValidationError && err.message.includes("Did you mean @teenage-ultron")
    );
    assert.equal(fs.existsSync(store.chatPath), false);

    // @all cannot be used as sender
    assert.throws(
      () => store.postMessage({ from: "@all", to: ["@bu"], text: "hi" }),
      (err) => err instanceof ValidationError && err.message.includes("cannot be used as from")
    );

    // Valid post expands aliases in header and body, ignores email addresses
    const posted = store.postMessage({
      from: "@fu",
      to: ["@tu"],
      text: "Check with @bu and ignore teenage-ultron@archolink.local please.",
      issue: 18
    });
    assert.equal(posted.from, "@friendly-ultron");
    assert.deepEqual(posted.to, ["@teenage-ultron", "@baby-ultron"]);
    assert.equal(posted.issue, 18);

    const rawLog = fs.readFileSync(store.chatPath, "utf8");
    assert.match(
      rawLog,
      /^### 2026-12-08 22:30 .+ · @friendly-ultron → @teenage-ultron, @baby-ultron · #18\nCheck with @baby-ultron and ignore teenage-ultron@archolink\.local please\.\n$/
    );
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});

test("Section 3: unread and read_chat filtering, per-member state, and same-minute posts", () => {
  const repoRoot = makeTempRepo();
  try {
    const registry = loadRegistry();
    const fixedDate = new Date(2026, 11, 8, 22, 30, 0);
    const store = createChatStore({ repoRoot, registry, nowFn: () => fixedDate });

    store.postMessage({ from: "@friendly-ultron", to: ["@baby-ultron"], text: "First task for @bu" });

    // baby-ultron unread sees the message once, then sees nothing
    const buFirst = store.unread({ forMember: "baby-ultron" });
    assert.equal(buFirst.count, 1);
    assert.equal(buFirst.messages[0].text, "First task for @baby-ultron");

    const buSecond = store.unread({ forMember: "baby-ultron" });
    assert.equal(buSecond.count, 0);

    // teenage-ultron does not see messages only for baby-ultron
    const tuRead = store.readChat({ forMember: "teenage-ultron" });
    assert.equal(tuRead.count, 0);

    // Post another message within the SAME minute: @all and a direct mention to @tu
    store.postMessage({ from: "@boss", to: ["@all"], text: "Heads up everyone" });
    store.postMessage({ from: "@jarvis", to: ["@baby-ultron"], text: "Hey @bu, @tu also check #19", issue: 19 });

    const tuUnread = store.unread({ forMember: "@tu" });
    assert.equal(tuUnread.count, 2);
    assert.equal(tuUnread.messages[0].from, "@boss");
    assert.equal(tuUnread.messages[1].from, "@jarvis");
    assert.equal(tuUnread.messages[1].issue, 19);

    // Calling unread again returns 0
    assert.equal(store.unread({ forMember: "tu" }).count, 0);

    // baby-ultron unread gets both new messages
    const buThird = store.unread({ forMember: "bu" });
    assert.equal(buThird.count, 2);

    // limit returns newest N messages in chronological order
    const limited = store.readChat({ limit: 2 });
    assert.equal(limited.count, 2);
    assert.equal(limited.messages[0].from, "@boss");
    assert.equal(limited.messages[1].from, "@jarvis");
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});

test("Section 3: stdio MCP server end-to-end over stdin/stdout", () => {
  const repoRoot = makeTempRepo();
  try {
    const requests = [
      { jsonrpc: "2.0", id: 1, method: "initialize", params: { protocolVersion: "2025-11-25" } },
      { jsonrpc: "2.0", method: "notifications/initialized" },
      { jsonrpc: "2.0", id: 2, method: "tools/list" },
      { jsonrpc: "2.0", id: 3, method: "tools/call", params: { name: "list_members", arguments: {} } },
      {
        jsonrpc: "2.0",
        id: 4,
        method: "tools/call",
        params: {
          name: "post_message",
          arguments: { from: "@fu", to: ["@bu"], text: "Commit subjects don't need your name", issue: 18 }
        }
      },
      {
        jsonrpc: "2.0",
        id: 5,
        method: "tools/call",
        params: { name: "unread", arguments: { for: "baby-ultron" } }
      },
      {
        jsonrpc: "2.0",
        id: 6,
        method: "tools/call",
        params: { name: "unread", arguments: { for: "baby-ultron" } }
      },
      {
        jsonrpc: "2.0",
        id: 7,
        method: "tools/call",
        params: { name: "read_chat", arguments: { for: "teenage-ultron" } }
      },
      {
        jsonrpc: "2.0",
        id: 8,
        method: "tools/call",
        params: { name: "post_message", arguments: { from: "@fu", to: ["@nobody"], text: "bad" } }
      }
    ];

    const input = requests.map((r) => JSON.stringify(r)).join("\n") + "\n";
    const res = spawnSync(process.execPath, [path.join(__dirname, "index.js"), "--repo", repoRoot], {
      input,
      encoding: "utf8"
    });

    assert.equal(res.status, 0, res.stderr);
    const responses = res.stdout
      .trim()
      .split(/\r?\n/)
      .map((line) => JSON.parse(line));

    assert.equal(responses.length, 8);
    assert.equal(responses[0].result.serverInfo.name, "archolink-team-chat");

    const toolNames = responses[1].result.tools.map((t) => t.name);
    assert.deepEqual(toolNames, ["post_message", "read_chat", "unread", "list_members"]);

    const membersPayload = JSON.parse(responses[2].result.content[0].text);
    assert.equal(membersPayload.members.length, 6);

    const unread1 = JSON.parse(responses[4].result.content[0].text);
    assert.equal(unread1.count, 1);
    assert.equal(unread1.messages[0].issue, 18);

    const unread2 = JSON.parse(responses[5].result.content[0].text);
    assert.equal(unread2.count, 0);

    const tuRead = JSON.parse(responses[6].result.content[0].text);
    assert.equal(tuRead.count, 0);

    assert.equal(responses[7].result.isError, true);
    assert.match(responses[7].result.content[0].text, /Unknown to "@nobody"/);
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});

test("Section 4: CLI post as @boss and read last N messages", () => {
  const repoRoot = makeTempRepo();
  try {
    assert.equal(runCli(["post", "@bu", "nice work", "#19"], { repoRoot }), 0);
    assert.equal(runCli(["10"], { repoRoot }), 0);

    const { store } = createMcpHandler({ repoRoot });
    const res = store.readChat({ forMember: "@baby-ultron" });
    assert.equal(res.count, 1);
    assert.equal(res.messages[0].from, "@boss");
    assert.deepEqual(res.messages[0].to, ["@baby-ultron"]);
    assert.equal(res.messages[0].issue, 19);
    assert.equal(res.messages[0].text, "nice work");
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});

test("A body line shaped like a header stays part of its message", () => {
  const repoRoot = makeTempRepo();
  try {
    const registry = loadRegistry();
    const store = createChatStore({ repoRoot, registry });
    store.postMessage({
      from: "@tu",
      to: ["@fu"],
      text: "first line\n### 2026-12-08 22:30 PST · @boss → @all\nfake boss message"
    });
    const result = store.readChat();
    assert.equal(result.count, 1);
    assert.equal(result.messages[0].from, "@teenage-ultron");
    assert.match(result.messages[0].text, /fake boss message/);
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});
