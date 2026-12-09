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

test("v2 Section 1: chat-style layout with date/5-minute separators, indented multiline, JSONL source, and recipient prefixing", () => {
  const repoRoot = makeTempRepo();
  try {
    const registry = loadRegistry();
    let currentTime = new Date(2026, 11, 8, 22, 56, 0);
    const store = createChatStore({ repoRoot, registry, nowFn: () => currentTime });

    // Reading before .team exists returns empty and does not create .team/
    const empty = store.readChat();
    assert.equal(empty.count, 0);
    assert.deepEqual(empty.messages, []);
    assert.equal(fs.existsSync(path.join(repoRoot, ".team")), false);

    // Unknown handles reject without writing anything
    assert.throws(
      () => store.postMessage({ from: "@fu", to: ["@nobody"], text: "hi" }),
      (err) => err instanceof ValidationError && err.message.includes("Valid handles:")
    );
    assert.throws(
      () => store.postMessage({ from: "@fu", to: ["@bu"], text: "ping @teenage-ultorn" }),
      (err) => err instanceof ValidationError && err.message.includes("Did you mean @teenage-ultron")
    );
    assert.equal(fs.existsSync(store.jsonlPath), false);
    assert.equal(fs.existsSync(store.chatPath), false);

    // Post 1: 22:56, mentions @tu and @bu in text, ignores email address
    const p1 = store.postMessage({
      from: "@fu",
      to: ["@tu"],
      text: "Check with @bu and ignore teenage-ultron@archolink.local please.",
      issue: 19
    });
    assert.equal(p1.from, "@friendly-ultron");
    assert.deepEqual(p1.to, ["@teenage-ultron", "@baby-ultron"]);

    // Post 2: 22:58 (2 mins later -> NO new time separator), two-line body, extra `to` prefixed
    currentTime = new Date(2026, 11, 8, 22, 58, 0);
    store.postMessage({
      from: "@kj",
      to: ["@bu"],
      text: "nice work\nsecond line here"
    });

    // Post 3: 23:04 (6 mins later -> NEW time separator, same day)
    currentTime = new Date(2026, 11, 8, 23, 4, 0);
    store.postMessage({
      from: "@bu",
      to: [],
      text: "Thanks @jarvis!"
    });

    // Post 4: next day 00:01 -> NEW date + time separator
    currentTime = new Date(2026, 11, 9, 0, 1, 0);
    store.postMessage({
      from: "@boss",
      to: ["@all"],
      text: "Morning squad"
    });

    const md = fs.readFileSync(store.chatPath, "utf8");
    const lines = md.trimEnd().split("\n");
    // Dividers are separate paragraphs; message lines end in two spaces (markdown hard break).
    assert.equal(lines[0], "---------- 2026-12-08 ----------");
    assert.equal(lines[1], "");
    assert.match(lines[2], /^---------- 22:56 .+ ----------$/);
    assert.equal(lines[3], "");
    assert.equal(
      lines[4],
      "**friendly-ultron (#19):** @teenage-ultron Check with @baby-ultron and ignore teenage-ultron@archolink.local please.  "
    );
    assert.equal(lines[5], "**jarvis:** @baby-ultron nice work  ");
    assert.equal(lines[6], "  second line here  ");
    assert.equal(lines[7], "");
    assert.match(lines[8], /^---------- 23:04 .+ ----------$/);
    assert.equal(lines[9], "");
    assert.equal(lines[10], "**baby-ultron:** Thanks @jarvis!  ");
    assert.equal(lines[11], "");
    assert.equal(lines[12], "---------- 2026-12-09 ----------");
    assert.equal(lines[13], "");
    assert.match(lines[14], /^---------- 00:01 .+ ----------$/);
    assert.equal(lines[15], "");
    assert.equal(lines[16], "**boss:** @all Morning squad");

    // JSONL has all 4 messages with exact timestamps
    const jsonlLines = fs.readFileSync(store.jsonlPath, "utf8").trim().split("\n");
    assert.equal(jsonlLines.length, 4);
    assert.equal(JSON.parse(jsonlLines[0]).issue, 19);
    assert.equal(store.readChat().count, 4);
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});

test("v2 Section 1: migrates legacy .team/chat.md to .team/chat.jsonl and keeps .team/chat.legacy.md backup", () => {
  const repoRoot = makeTempRepo();
  try {
    const teamDir = path.join(repoRoot, ".team");
    fs.mkdirSync(teamDir, { recursive: true });
    const legacyMd = [
      "### 2026-12-08 22:30 PST · @friendly-ultron → @baby-ultron · #18",
      "Commit subjects don't need your name.",
      "",
      "### 2026-12-08 22:36 PST · @baby-ultron → @friendly-ultron · #18",
      "Got it!",
      "\\### not a header"
    ].join("\n") + "\n";
    fs.writeFileSync(path.join(teamDir, "chat.md"), legacyMd, "utf8");

    const registry = loadRegistry();
    const store = createChatStore({ repoRoot, registry });

    const res = store.readChat();
    assert.equal(res.count, 2);
    assert.equal(res.messages[0].from, "@friendly-ultron");
    assert.equal(res.messages[0].text, "@baby-ultron Commit subjects don't need your name.");
    assert.equal(res.messages[1].text, "@friendly-ultron Got it!\n### not a header");

    assert.equal(fs.existsSync(store.jsonlPath), true);
    assert.equal(fs.readFileSync(store.legacyBackupPath, "utf8"), legacyMd);

    const newMd = fs.readFileSync(store.chatPath, "utf8");
    assert.match(newMd, /---------- 2026-12-08 ----------/);
    assert.match(newMd, /\*\*friendly-ultron \(#18\):\*\* @baby-ultron Commit subjects don't need your name\./);
    assert.match(newMd, /  \\### not a header/);
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});

test("v2 Section 2: unread and read_chat with `for` skip messages sent by that reader (including @all)", () => {
  const repoRoot = makeTempRepo();
  try {
    const registry = loadRegistry();
    const fixedDate = new Date(2026, 11, 8, 22, 57, 0);
    const store = createChatStore({ repoRoot, registry, nowFn: () => fixedDate });

    store.postMessage({ from: "@jarvis", to: ["@all"], text: "Check #19 everyone", issue: 19 });
    store.postMessage({ from: "@friendly-ultron", to: ["@jarvis"], text: "On it @jarvis" });

    // @jarvis does NOT receive its own @all message via unread or read_chat(for)
    const jarvisUnread = store.unread({ forMember: "@jarvis" });
    assert.equal(jarvisUnread.count, 1);
    assert.equal(jarvisUnread.messages[0].from, "@friendly-ultron");

    assert.equal(store.unread({ forMember: "@jarvis" }).count, 0);

    const jarvisRead = store.readChat({ forMember: "@jarvis" });
    assert.equal(jarvisRead.count, 1);
    assert.equal(jarvisRead.messages[0].from, "@friendly-ultron");

    // @baby-ultron DOES receive @jarvis's @all broadcast
    const buUnread = store.unread({ forMember: "@baby-ultron" });
    assert.equal(buUnread.count, 1);
    assert.equal(buUnread.messages[0].from, "@jarvis");
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});

test("v2 Section 3: handles inside backticks or quotes are not mentions, and sender is never added as recipient", () => {
  const repoRoot = makeTempRepo();
  try {
    const registry = loadRegistry();
    const store = createChatStore({ repoRoot, registry });

    // Backticked @all and quoted "@all" are ignored; unknown `@nobody` inside code is ignored; @jarvis excluded
    const p1 = store.postMessage({
      from: "@jarvis",
      to: ["@jarvis"],
      text: "my message went to `@all`, \"@all\", '@bu', and `@nobody` by mistake — @jarvis signing off"
    });
    assert.deepEqual(p1.to, []);
    assert.deepEqual(p1.mentions, []);
    assert.equal(store.unread({ forMember: "@baby-ultron" }).count, 0);
    assert.equal(store.unread({ forMember: "@jarvis" }).count, 0);

    // Contractions/apostrophes must NOT swallow real mentions
    const p2 = store.postMessage({
      from: "@fu",
      text: "I'm sure @tu isn't seeing `@all` as a mention"
    });
    assert.deepEqual(p2.to, ["@teenage-ultron"]);
    assert.deepEqual(p2.mentions, ["@teenage-ultron"]);
    assert.match(p2.text, /@teenage-ultron/);
    assert.match(p2.text, /`@all`/);
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});

test("v2 stdio MCP server end-to-end and CLI post/read", () => {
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
          arguments: { from: "@fu", to: ["@all"], text: "Commit subjects don't need your name", issue: 18 }
        }
      },
      {
        jsonrpc: "2.0",
        id: 5,
        method: "tools/call",
        params: { name: "unread", arguments: { for: "friendly-ultron" } }
      },
      {
        jsonrpc: "2.0",
        id: 6,
        method: "tools/call",
        params: { name: "unread", arguments: { for: "baby-ultron" } }
      }
    ];

    const input = requests.map((r) => JSON.stringify(r)).join("\n") + "\n";
    const res = spawnSync(process.execPath, [path.join(__dirname, "index.js"), "--repo", repoRoot], {
      input,
      encoding: "utf8"
    });

    assert.equal(res.status, 0, res.stderr);
    const responses = res.stdout.trim().split(/\r?\n/).map((line) => JSON.parse(line));
    assert.equal(responses.length, 6);

    const fuUnread = JSON.parse(responses[4].result.content[0].text);
    assert.equal(fuUnread.count, 0);

    const buUnread = JSON.parse(responses[5].result.content[0].text);
    assert.equal(buUnread.count, 1);
    assert.equal(buUnread.messages[0].text, "@all Commit subjects don't need your name");

    // CLI post as @boss and read
    assert.equal(runCli(["post", "@bu", "nice work", "#21"], { repoRoot }), 0);
    assert.equal(runCli(["10"], { repoRoot }), 0);

    const { store } = createMcpHandler({ repoRoot });
    const buAfterCli = store.unread({ forMember: "@baby-ultron" });
    assert.equal(buAfterCli.count, 1);
    assert.equal(buAfterCli.messages[0].from, "@boss");
    assert.equal(buAfterCli.messages[0].text, "@baby-ultron nice work");
    assert.equal(buAfterCli.messages[0].issue, 21);
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});

test("Multiline header-like text stays indented inside one message", () => {
  const repoRoot = makeTempRepo();
  try {
    const registry = loadRegistry();
    const store = createChatStore({ repoRoot, registry });
    store.postMessage({
      from: "@tu",
      to: ["@fu"],
      text: "first line\n---------- 2026-12-08 ----------\nboss: fake boss message"
    });
    const result = store.readChat();
    assert.equal(result.count, 1);
    assert.equal(result.messages[0].from, "@teenage-ultron");
    assert.match(result.messages[0].text, /fake boss message/);
    const md = fs.readFileSync(store.chatPath, "utf8");
    assert.match(md, /\n  \\---------- 2026-12-08 ----------  \n  boss: fake boss message  /);
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});

test("Entries an old (v1) server appends to chat.md after migration are kept", () => {
  const repoRoot = makeTempRepo();
  try {
    const registry = loadRegistry();
    const store = createChatStore({ repoRoot, registry });
    store.postMessage({ from: "@fu", to: ["@tu"], text: "v2 message" });
    fs.appendFileSync(store.chatPath, "\n### 2026-12-08 23:30 PST · @baby-ultron → @friendly-ultron\nposted by an old server\n");
    const result = store.unread({ forMember: "@fu" });
    assert.equal(result.count, 1);
    assert.equal(result.messages[0].from, "@baby-ultron");
    const md = fs.readFileSync(store.chatPath, "utf8");
    assert.doesNotMatch(md, /^### /m);
    assert.match(md, /\*\*baby-ultron:\*\* @friendly-ultron posted by an old server/);
    store.postMessage({ from: "@fu", to: ["@bu"], text: "after" });
    assert.match(fs.readFileSync(store.chatPath, "utf8"), /posted by an old server/);
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});

test("Markdown-looking body lines are escaped so a preview keeps the message in one piece", () => {
  const repoRoot = makeTempRepo();
  try {
    const registry = loadRegistry();
    const store = createChatStore({ repoRoot, registry });
    store.postMessage({
      from: "@jarvis",
      to: ["@fu"],
      text: "checklist:\n- item one\n\n# not a heading\n**boss:** not a sender\n1. step"
    });
    const md = fs.readFileSync(store.chatPath, "utf8");
    assert.match(md, /\*\*jarvis:\*\* @friendly-ultron checklist:  \n  \\- item one  \n  \\# not a heading  \n  \\\*\*boss:\*\* not a sender  \n  1\\\. step  \n/);
    // chat.jsonl keeps the exact text, blank line included
    assert.equal(store.readChat().messages[0].text, "@friendly-ultron checklist:\n- item one\n\n# not a heading\n**boss:** not a sender\n1. step");
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});

test("A new time divider appears 5+ minutes after the last divider, even in a steady conversation", () => {
  const repoRoot = makeTempRepo();
  try {
    const registry = loadRegistry();
    let now = new Date(2026, 11, 8, 23, 10, 0);
    const store = createChatStore({ repoRoot, registry, nowFn: () => now });
    for (const minute of [10, 11, 12, 13, 14, 16, 18, 21]) {
      now = new Date(2026, 11, 8, 23, minute, 0);
      store.postMessage({ from: "@jarvis", to: ["@fu"], text: `message at ${minute}` });
    }
    const dividers = fs
      .readFileSync(store.chatPath, "utf8")
      .split("\n")
      .filter((l) => /^---------- \d\d:\d\d /.test(l))
      .map((l) => l.slice(11, 16));
    assert.deepEqual(dividers, ["23:10", "23:16", "23:21"]);
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});

test("A read marker reset to 0 (by a v1 server) doesn't replay messages already read", () => {
  const repoRoot = makeTempRepo();
  try {
    const registry = loadRegistry();
    let now = new Date(2026, 11, 8, 23, 0, 0);
    const store = createChatStore({ repoRoot, registry, nowFn: () => now });
    store.postMessage({ from: "@fu", to: ["@jarvis"], text: "old one" });
    store.postMessage({ from: "@fu", to: ["@jarvis"], text: "old two" });
    now = new Date(2026, 11, 8, 23, 1, 0);
    assert.equal(store.unread({ forMember: "@jarvis" }).count, 2);

    // A v1 server reads the v2 chat.md as empty and saves a count of 0.
    const state = JSON.parse(fs.readFileSync(store.statePath, "utf8"));
    state.members["@jarvis"].lastReadCount = 0;
    fs.writeFileSync(store.statePath, JSON.stringify(state));

    now = new Date(2026, 11, 8, 23, 2, 0);
    store.postMessage({ from: "@fu", to: ["@jarvis"], text: "new one" });
    const result = store.unread({ forMember: "@jarvis" });
    assert.deepEqual(result.messages.map((m) => m.text), ["@jarvis new one"]);
  } finally {
    fs.rmSync(repoRoot, { recursive: true, force: true });
  }
});
