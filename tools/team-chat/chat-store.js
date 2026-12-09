"use strict";

const fs = require("fs");
const path = require("path");
const { ValidationError } = require("./registry");

const LEGACY_HEADER_REGEX = /^### (\d{4}-\d{2}-\d{2} \d{2}:\d{2}) ([^·\n]+?) · (@[a-zA-Z0-9_-]+) → ([^·\n]+?)(?: · #(\d+))?$/;
const FIVE_MINUTES_MS = 5 * 60 * 1000;
const READ_SLACK_MS = 5 * 1000;

function pad2(n) {
  return String(n).padStart(2, "0");
}

function getLocalTimeZoneAbbr(date) {
  try {
    const parts = new Intl.DateTimeFormat("en-US", { timeZoneName: "short" }).formatToParts(date);
    const tzPart = parts.find((p) => p.type === "timeZoneName");
    if (tzPart && tzPart.value) {
      return tzPart.value.trim();
    }
  } catch {
    // Fall back to UTC offset below if Intl timezone formatting is unavailable.
  }
  const offsetMin = -date.getTimezoneOffset();
  const sign = offsetMin >= 0 ? "+" : "-";
  const abs = Math.abs(offsetMin);
  return `UTC${sign}${pad2(Math.floor(abs / 60))}:${pad2(abs % 60)}`;
}

function formatLocalParts(date = new Date()) {
  const yyyy = date.getFullYear();
  const mm = pad2(date.getMonth() + 1);
  const dd = pad2(date.getDate());
  const hh = pad2(date.getHours());
  const min = pad2(date.getMinutes());
  const tz = getLocalTimeZoneAbbr(date);
  return {
    dateStr: `${yyyy}-${mm}-${dd}`,
    timeStr: `${hh}:${min}`,
    timezone: tz,
    timeTz: `${hh}:${min} ${tz}`,
    formatted: `${yyyy}-${mm}-${dd} ${hh}:${min} ${tz}`
  };
}

function parseLocalDateTime(dateTimeStr) {
  const match = /^(\d{4})-(\d{2})-(\d{2}) (\d{2}):(\d{2})$/.exec(dateTimeStr);
  if (!match) {
    return null;
  }
  return new Date(
    Number(match[1]),
    Number(match[2]) - 1,
    Number(match[3]),
    Number(match[4]),
    Number(match[5]),
    0,
    0
  );
}

function parseSinceTimestamp(sinceRaw) {
  const trimmed = String(sinceRaw).trim();
  const dateOnly = /^(\d{4})-(\d{2})-(\d{2})$/.exec(trimmed);
  if (dateOnly) {
    return new Date(Number(dateOnly[1]), Number(dateOnly[2]) - 1, Number(dateOnly[3]), 0, 0, 0, 0);
  }

  const logFormat = /^(\d{4})-(\d{2})-(\d{2})[ T](\d{2}):(\d{2})(?::(\d{2}))?(?:\s+[A-Za-z0-9_+-/:]+)?$/.exec(trimmed);
  if (logFormat && !/[Zz]|[+-]\d{2}:?\d{2}$/.test(trimmed)) {
    return new Date(
      Number(logFormat[1]),
      Number(logFormat[2]) - 1,
      Number(logFormat[3]),
      Number(logFormat[4]),
      Number(logFormat[5]),
      Number(logFormat[6] || 0),
      0
    );
  }

  const parsed = new Date(trimmed);
  if (Number.isNaN(parsed.getTime())) {
    throw new ValidationError(
      `Invalid "since" value "${sinceRaw}". Use "last" (with "for") or a timestamp like "2026-12-08 22:30" or ISO-8601.`
    );
  }
  return parsed;
}

function parseIssueNumber(issue) {
  if (issue === undefined || issue === null || issue === "") {
    return null;
  }
  const normalized = String(issue).trim().replace(/^#/, "");
  if (!/^\d+$/.test(normalized) || Number(normalized) <= 0) {
    throw new ValidationError(`Invalid issue number "${issue}". Expected a positive integer (e.g. 19 or "#19").`);
  }
  return Number(normalized);
}

function prefixExtraRecipients(text, extraRecipients) {
  if (!extraRecipients || extraRecipients.length === 0) {
    return text;
  }
  return `${extraRecipients.join(" ")} ${text}`;
}

function parseLegacyChatLog(content, registry) {
  if (!content || !content.trim()) {
    return [];
  }

  const lines = content.replace(/\r\n/g, "\n").split("\n");
  const entries = [];
  let current = null;

  function flush() {
    if (!current) return;
    const rawBody = current.bodyLines.join("\n").trim().replace(/^\\###/gm, "###");
    const { text: expandedBody, mentions } = registry.extractAndExpandMentions(rawBody, {
      excludeHandle: current.from,
      ignoreUnknown: true
    });

    const resolvedTargets = [];
    const seen = new Set();
    for (const rawTarget of current.to) {
      let handle = rawTarget;
      try {
        handle = registry.resolveMember(rawTarget).handle;
      } catch {
        // Keep historical token if registry no longer contains it.
      }
      if (handle !== current.from && !seen.has(handle)) {
        seen.add(handle);
        resolvedTargets.push(handle);
      }
    }

    const extraRecipients = resolvedTargets.filter((h) => !mentions.includes(h));
    const finalText = prefixExtraRecipients(expandedBody, extraRecipients);
    for (const m of mentions) {
      if (!seen.has(m)) {
        seen.add(m);
        resolvedTargets.push(m);
      }
    }

    const localDate = current.localDate || new Date();
    entries.push({
      time: localDate.toISOString(),
      timestamp: `${current.dateTime} ${current.timezone}`,
      from: current.from,
      to: resolvedTargets,
      mentions,
      issue: current.issue,
      text: finalText
    });
    current = null;
  }

  for (const line of lines) {
    const match = LEGACY_HEADER_REGEX.exec(line);
    if (match) {
      flush();
      const recipients = match[4]
        .split(",")
        .map((s) => s.trim())
        .filter(Boolean);
      current = {
        dateTime: match[1],
        timezone: match[2].trim(),
        localDate: parseLocalDateTime(match[1]),
        from: match[3],
        to: recipients,
        issue: match[5] ? Number(match[5]) : null,
        bodyLines: []
      };
    } else if (current) {
      current.bodyLines.push(line);
    }
  }
  flush();

  return entries;
}

const HARD_BREAK = "  ";

/**
 * Continuation lines are indented, but markdown still turns a line starting with "#", ">", "-",
 * "*", "+", "=", "|", a code fence or "1." into a heading, quote, list or rule (or a fake bold
 * sender), so escape that first character.
 */
function escapeLineStart(line) {
  return line
    .replace(/^(\s*)([#>*+=|`~-])/, (m, space, mark) => `${space}\\${mark}`)
    .replace(/^(\s*)(\d+)([.)])/, (m, space, digits, mark) => `${space}${digits}\\${mark}`);
}

function renderChatMarkdown(entries) {
  if (!entries || entries.length === 0) {
    return "";
  }

  const lines = [];
  let prevDateStr = null;
  let prevMs = null;

  for (const entry of entries) {
    const entryDate = new Date(entry.time);
    const entryMs = entryDate.getTime();
    const parts = formatLocalParts(entryDate);

    const isNewDay = parts.dateStr !== prevDateStr;
    // A new time divider once 5+ minutes have passed since the last divider (not since the previous
    // message), so a steady conversation still gets a fresh divider every 5 minutes or so.
    const isFiveMinGap = prevMs === null || entryMs - prevMs >= FIVE_MINUTES_MS;

    if (isNewDay) {
      if (lines.length > 0) {
        lines.push("");
      }
      lines.push(`---------- ${parts.dateStr} ----------`);
      lines.push("");
      lines.push(`---------- ${parts.timeTz} ----------`);
      lines.push("");
      prevMs = entryMs;
    } else if (isFiveMinGap) {
      lines.push("");
      lines.push(`---------- ${parts.timeTz} ----------`);
      lines.push("");
      prevMs = entryMs;
    }

    // In a markdown preview the messages under one divider form one paragraph, so every line ends
    // with two spaces (a hard line break). The bold name sets each message apart from its
    // continuation lines.
    const senderName = entry.from.replace(/^@/, "");
    const issueSuffix = entry.issue ? ` (#${entry.issue})` : "";
    const textLines = String(entry.text || "").replace(/\r\n/g, "\n").split("\n");
    lines.push(`**${senderName}${issueSuffix}:** ${textLines[0]}${HARD_BREAK}`);
    for (let i = 1; i < textLines.length; i += 1) {
      // A blank line would end the paragraph and split the message in a preview; chat.jsonl keeps it.
      if (!textLines[i].trim()) continue;
      lines.push(`  ${escapeLineStart(textLines[i])}${HARD_BREAK}`);
    }

    prevDateStr = parts.dateStr;
  }

  return `${lines.join("\n")}\n`;
}

function createChatStore({ repoRoot, registry, nowFn = () => new Date() }) {
  const teamDir = path.join(repoRoot, ".team");
  const chatPath = path.join(teamDir, "chat.md");
  const jsonlPath = path.join(teamDir, "chat.jsonl");
  const legacyBackupPath = path.join(teamDir, "chat.legacy.md");
  const statePath = path.join(teamDir, "state.json");

  function readState() {
    if (!fs.existsSync(statePath)) {
      return { members: {} };
    }
    try {
      const parsed = JSON.parse(fs.readFileSync(statePath, "utf8"));
      return parsed && typeof parsed === "object" && parsed.members
        ? parsed
        : { members: {} };
    } catch {
      return { members: {} };
    }
  }

  function writeState(state) {
    fs.mkdirSync(teamDir, { recursive: true });
    fs.writeFileSync(statePath, `${JSON.stringify(state, null, 2)}\n`, "utf8");
  }

  function ensureMigrated() {
    if (!fs.existsSync(chatPath)) {
      return;
    }
    if (fs.existsSync(jsonlPath)) {
      importStrayLegacyEntries();
      return;
    }
    const existingMd = fs.readFileSync(chatPath, "utf8");
    const legacyEntries = parseLegacyChatLog(existingMd, registry);
    if (legacyEntries.length === 0) {
      return;
    }

    fs.mkdirSync(teamDir, { recursive: true });
    if (!fs.existsSync(legacyBackupPath)) {
      fs.writeFileSync(legacyBackupPath, existingMd, "utf8");
    }
    const jsonlContent = legacyEntries.map((e) => JSON.stringify(e)).join("\n") + "\n";
    fs.writeFileSync(jsonlPath, jsonlContent, "utf8");
    fs.writeFileSync(chatPath, renderChatMarkdown(legacyEntries), "utf8");
  }

  /**
   * A team-chat server started before v2 still appends old "### ..." entries to chat.md. Move any
   * such entries into the JSONL (and re-render) so the next render doesn't wipe them.
   */
  function importStrayLegacyEntries() {
    const md = fs.readFileSync(chatPath, "utf8");
    if (!/^### /m.test(md)) {
      return;
    }
    const stray = parseLegacyChatLog(md.slice(md.search(/^### /m)), registry);
    if (stray.length === 0) {
      return;
    }
    fs.appendFileSync(jsonlPath, stray.map((e) => JSON.stringify(e)).join("\n") + "\n", "utf8");
    const all = fs.readFileSync(jsonlPath, "utf8").split(/\r?\n/).filter((l) => l.trim()).map((l) => JSON.parse(l));
    fs.writeFileSync(chatPath, renderChatMarkdown(all), "utf8");
  }

  function loadMessages() {
    ensureMigrated();
    if (!fs.existsSync(jsonlPath)) {
      return [];
    }
    const content = fs.readFileSync(jsonlPath, "utf8");
    const entries = [];
    for (const line of content.split(/\r?\n/)) {
      if (!line.trim()) continue;
      const parsed = JSON.parse(line);
      const timeMs = new Date(parsed.time).getTime();
      entries.push({
        index: entries.length,
        time: parsed.time,
        timestamp: parsed.timestamp || formatLocalParts(new Date(parsed.time)).formatted,
        localTimeMs: Number.isNaN(timeMs) ? 0 : timeMs,
        from: parsed.from,
        to: Array.isArray(parsed.to) ? parsed.to : [],
        mentions: Array.isArray(parsed.mentions) ? parsed.mentions : [],
        issue: parsed.issue ?? null,
        text: parsed.text || ""
      });
    }
    return entries;
  }

  function messageMatchesMember(entry, handle) {
    if (entry.to.includes(handle) || entry.to.includes("@all")) {
      return true;
    }
    if (entry.mentions.includes(handle) || entry.mentions.includes("@all")) {
      return true;
    }
    return false;
  }

  function postMessage({ from, to, text, issue }) {
    const sender = registry.resolveMember(from, { requirePoster: true, fieldName: "from" });

    if (typeof text !== "string" || !text.trim()) {
      throw new ValidationError("Message text cannot be empty.");
    }

    const toList = Array.isArray(to)
      ? to
      : typeof to === "string" && to.trim()
        ? [to]
        : [];

    const explicitTargets = [];
    const seenTargets = new Set();
    for (const rawTarget of toList) {
      const target = registry.resolveMember(rawTarget, { requirePoster: false, fieldName: "to" });
      if (target.handle !== sender.handle && !seenTargets.has(target.handle)) {
        seenTargets.add(target.handle);
        explicitTargets.push(target.handle);
      }
    }

    const normalizedRawText = text.replace(/\r\n/g, "\n").trim();
    const { text: expandedText, mentions } = registry.extractAndExpandMentions(normalizedRawText, {
      excludeHandle: sender.handle
    });

    const missingFromText = explicitTargets.filter((handle) => !mentions.includes(handle));
    const finalText = prefixExtraRecipients(expandedText, missingFromText);

    const resolvedTargets = [...explicitTargets];
    for (const mentionHandle of mentions) {
      if (!seenTargets.has(mentionHandle)) {
        seenTargets.add(mentionHandle);
        resolvedTargets.push(mentionHandle);
      }
    }

    ensureMigrated();

    const issueNumber = parseIssueNumber(issue);
    const now = nowFn();
    const ts = formatLocalParts(now);

    const record = {
      time: now.toISOString(),
      timestamp: ts.formatted,
      from: sender.handle,
      to: resolvedTargets,
      mentions,
      issue: issueNumber,
      text: finalText
    };

    const existing = loadMessages();
    const updated = [...existing, record];

    fs.mkdirSync(teamDir, { recursive: true });
    fs.appendFileSync(jsonlPath, `${JSON.stringify(record)}\n`, "utf8");
    fs.writeFileSync(chatPath, renderChatMarkdown(updated), "utf8");

    return {
      time: record.time,
      timestamp: record.timestamp,
      from: record.from,
      to: record.to,
      mentions: record.mentions,
      issue: record.issue,
      text: record.text,
      chatPath,
      jsonlPath
    };
  }

  function updateReadMarker(handle, totalCount) {
    const state = readState();
    state.members[handle] = {
      lastReadCount: totalCount,
      lastReadAt: nowFn().toISOString()
    };
    writeState(state);
  }

  function readChat({ forMember, since, limit } = {}) {
    let targetHandle = null;
    if (forMember !== undefined && forMember !== null && String(forMember).trim() !== "") {
      targetHandle = registry.resolveMember(forMember, { requirePoster: false, fieldName: "for" }).handle;
    }

    if (limit !== undefined && limit !== null) {
      if (!Number.isInteger(limit) || limit <= 0) {
        throw new ValidationError(`Invalid "limit" value "${limit}". Expected a positive integer.`);
      }
    }

    const allMessages = loadMessages();
    let filtered = allMessages;

    if (targetHandle) {
      filtered = filtered.filter((m) => m.from !== targetHandle && messageMatchesMember(m, targetHandle));
    }

    if (since !== undefined && since !== null && String(since).trim() !== "") {
      const sinceStr = String(since).trim();
      if (sinceStr.toLowerCase() === "last") {
        if (!targetHandle) {
          throw new ValidationError(`"since: last" requires the "for" parameter so the member's last-read marker can be looked up.`);
        }
        const state = readState();
        const marker = state.members[targetHandle];
        if (marker) {
          // Two clues to where the reader stopped: how many messages they had seen, and when.
          // Use whichever points later, so one bad clue can't replay old messages. (A team-chat server
          // still on v1 reads the v2 chat.md as empty and saves a count of 0.) The time clue allows
          // a few seconds of slack so a message posted during the read is never skipped.
          let start = 0;
          if (typeof marker.lastReadCount === "number" && marker.lastReadCount <= allMessages.length) {
            start = marker.lastReadCount;
          }
          const markerMs = marker.lastReadAt ? new Date(marker.lastReadAt).getTime() : NaN;
          if (!Number.isNaN(markerMs)) {
            const firstNewer = allMessages.findIndex((m) => m.localTimeMs > markerMs - READ_SLACK_MS);
            start = Math.max(start, firstNewer === -1 ? allMessages.length : firstNewer);
          }
          filtered = filtered.filter((m) => m.index >= start);
        }
      } else {
        const sinceDate = parseSinceTimestamp(sinceStr);
        const sinceMs = sinceDate.getTime();
        filtered = filtered.filter((m) => m.localTimeMs >= sinceMs);
      }
    }

    if (limit !== undefined && limit !== null && filtered.length > limit) {
      filtered = filtered.slice(filtered.length - limit);
    }

    if (targetHandle) {
      updateReadMarker(targetHandle, allMessages.length);
    }

    return {
      totalInLog: allMessages.length,
      count: filtered.length,
      messages: filtered.map((m) => ({
        time: m.time,
        timestamp: m.timestamp,
        from: m.from,
        to: m.to,
        mentions: m.mentions,
        issue: m.issue,
        text: m.text
      }))
    };
  }

  function unread({ forMember }) {
    if (forMember === undefined || forMember === null || String(forMember).trim() === "") {
      throw new ValidationError(`Missing required "for" parameter.`);
    }
    return readChat({ forMember, since: "last" });
  }

  return {
    chatPath,
    jsonlPath,
    legacyBackupPath,
    statePath,
    postMessage,
    readChat,
    unread,
    loadMessages
  };
}

module.exports = {
  createChatStore,
  formatLocalParts,
  parseLegacyChatLog,
  renderChatMarkdown
};
