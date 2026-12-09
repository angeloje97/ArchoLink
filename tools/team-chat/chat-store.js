"use strict";

const fs = require("fs");
const path = require("path");
const { ValidationError } = require("./registry");

const HEADER_REGEX = /^### (\d{4}-\d{2}-\d{2} \d{2}:\d{2}) ([^·\n]+?) · (@[a-zA-Z0-9_-]+) → ([^·\n]+?)(?: · #(\d+))?$/;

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

function formatLocalTimestamp(date = new Date()) {
  const yyyy = date.getFullYear();
  const mm = pad2(date.getMonth() + 1);
  const dd = pad2(date.getDate());
  const hh = pad2(date.getHours());
  const min = pad2(date.getMinutes());
  const tz = getLocalTimeZoneAbbr(date);
  return {
    dateTime: `${yyyy}-${mm}-${dd} ${hh}:${min}`,
    timezone: tz,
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

function parseChatLog(content, registry) {
  if (!content || !content.trim()) {
    return [];
  }

  const lines = content.replace(/\r\n/g, "\n").split("\n");
  const entries = [];
  let current = null;

  function flush() {
    if (!current) return;
    const body = current.bodyLines.join("\n").trim();
    const mentions = [];
    const seen = new Set();
    const mentionMatches = body.matchAll(/(^|[^a-zA-Z0-9_])@([a-zA-Z0-9_-]+)/g);
    for (const m of mentionMatches) {
      try {
        const resolved = registry.resolveMember(`@${m[2]}`);
        if (!seen.has(resolved.handle)) {
          seen.add(resolved.handle);
          mentions.push(resolved.handle);
        }
      } catch {
        // Ignore unknown tokens in pre-existing manual log entries when reading.
      }
    }

    entries.push({
      index: entries.length,
      timestamp: `${current.dateTime} ${current.timezone}`,
      dateTime: current.dateTime,
      timezone: current.timezone,
      localTimeMs: current.localDate ? current.localDate.getTime() : 0,
      from: current.from,
      to: current.to,
      mentions,
      issue: current.issue,
      text: body
    });
    current = null;
  }

  for (const line of lines) {
    const match = HEADER_REGEX.exec(line);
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

function createChatStore({ repoRoot, registry, nowFn = () => new Date() }) {
  const teamDir = path.join(repoRoot, ".team");
  const chatPath = path.join(teamDir, "chat.md");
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

  function loadMessages() {
    if (!fs.existsSync(chatPath)) {
      return [];
    }
    const content = fs.readFileSync(chatPath, "utf8");
    return parseChatLog(content, registry);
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

    const resolvedTargets = [];
    const seenTargets = new Set();
    for (const rawTarget of toList) {
      const target = registry.resolveMember(rawTarget, { requirePoster: false, fieldName: "to" });
      if (!seenTargets.has(target.handle)) {
        seenTargets.add(target.handle);
        resolvedTargets.push(target.handle);
      }
    }

    // A body line shaped like an entry header would split this message in two (and could fake a
    // sender), so escape a leading "###" in the body.
    const normalizedRawText = text
      .replace(/\r\n/g, "\n")
      .trim()
      .replace(/^###/gm, "\\###");
    const { text: expandedText, mentions } = registry.extractAndExpandMentions(normalizedRawText);

    for (const mentionHandle of mentions) {
      if (!seenTargets.has(mentionHandle)) {
        seenTargets.add(mentionHandle);
        resolvedTargets.push(mentionHandle);
      }
    }

    if (resolvedTargets.length === 0) {
      resolvedTargets.push("@all");
    }

    const issueNumber = parseIssueNumber(issue);
    const ts = formatLocalTimestamp(nowFn());
    const issueSuffix = issueNumber ? ` · #${issueNumber}` : "";
    const header = `### ${ts.formatted} · ${sender.handle} → ${resolvedTargets.join(", ")}${issueSuffix}`;
    const entryBlock = `${header}\n${expandedText}\n`;

    fs.mkdirSync(teamDir, { recursive: true });
    let prefix = "";
    if (fs.existsSync(chatPath)) {
      const existing = fs.readFileSync(chatPath, "utf8");
      if (existing.length > 0) {
        prefix = existing.endsWith("\n\n") ? "" : existing.endsWith("\n") ? "\n" : "\n\n";
      }
    }
    fs.appendFileSync(chatPath, `${prefix}${entryBlock}`, "utf8");

    return {
      timestamp: ts.formatted,
      from: sender.handle,
      to: resolvedTargets,
      mentions,
      issue: issueNumber,
      text: expandedText,
      chatPath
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
      filtered = filtered.filter((m) => messageMatchesMember(m, targetHandle));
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
          if (typeof marker.lastReadCount === "number" && marker.lastReadCount <= allMessages.length) {
            filtered = filtered.filter((m) => m.index >= marker.lastReadCount);
          } else if (marker.lastReadAt) {
            const markerMs = new Date(marker.lastReadAt).getTime();
            if (!Number.isNaN(markerMs)) {
              filtered = filtered.filter((m) => m.localTimeMs >= markerMs);
            }
          }
        }
      } else {
        const sinceDate = parseSinceTimestamp(sinceStr);
        // Stored timestamps are minute-precision; floor the query to the minute for inclusive comparison.
        const sinceMinuteMs = Math.floor(sinceDate.getTime() / 60000) * 60000;
        filtered = filtered.filter((m) => m.localTimeMs >= sinceMinuteMs);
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
    statePath,
    postMessage,
    readChat,
    unread,
    loadMessages
  };
}

module.exports = {
  createChatStore,
  formatLocalTimestamp,
  parseChatLog
};
