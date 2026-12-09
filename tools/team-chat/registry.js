"use strict";

const fs = require("fs");
const path = require("path");

class ValidationError extends Error {
  constructor(message) {
    super(message);
    this.name = "ValidationError";
  }
}

function normalizeToken(raw) {
  if (typeof raw !== "string") {
    return "";
  }
  return raw.trim().replace(/^@+/, "").toLowerCase();
}

function levenshtein(a, b) {
  const rows = a.length + 1;
  const cols = b.length + 1;
  const dp = Array.from({ length: rows }, () => new Array(cols).fill(0));
  for (let i = 0; i < rows; i += 1) dp[i][0] = i;
  for (let j = 0; j < cols; j += 1) dp[0][j] = j;
  for (let i = 1; i < rows; i += 1) {
    for (let j = 1; j < cols; j += 1) {
      const cost = a[i - 1] === b[j - 1] ? 0 : 1;
      dp[i][j] = Math.min(
        dp[i - 1][j] + 1,
        dp[i][j - 1] + 1,
        dp[i - 1][j - 1] + cost
      );
    }
  }
  return dp[a.length][b.length];
}

/**
 * Splits text into plain segments and protected (backtick/quoted) segments so
 * handles inside code spans or quotes are not treated as @mentions.
 */
function splitProtectedSegments(text) {
  const segments = [];
  let i = 0;
  let plainStart = 0;

  function flushPlain(end) {
    if (end > plainStart) {
      segments.push({ text: text.slice(plainStart, end), protected: false });
    }
  }

  while (i < text.length) {
    const ch = text[i];

    // Backtick code spans (`...` or ```...```)
    if (ch === "`") {
      let tickCount = 1;
      while (i + tickCount < text.length && text[i + tickCount] === "`") {
        tickCount += 1;
      }
      const fence = "`".repeat(tickCount);
      const closeIdx = text.indexOf(fence, i + tickCount);
      if (closeIdx !== -1) {
        flushPlain(i);
        const end = closeIdx + tickCount;
        segments.push({ text: text.slice(i, end), protected: true });
        i = end;
        plainStart = i;
        continue;
      }
      i += tickCount;
      continue;
    }

    // Double-quoted spans ("...")
    if (ch === "\"") {
      let j = i + 1;
      let closed = false;
      while (j < text.length) {
        if (text[j] === "\\") {
          j += 2;
          continue;
        }
        if (text[j] === "\"") {
          closed = true;
          j += 1;
          break;
        }
        j += 1;
      }
      if (closed) {
        flushPlain(i);
        segments.push({ text: text.slice(i, j), protected: true });
        i = j;
        plainStart = i;
        continue;
      }
    }

    // Single-quoted spans ('...'), avoiding apostrophes inside words like I'm or boss's
    if (ch === "'" && (i === 0 || /[\s(\[{,:;]/.test(text[i - 1]))) {
      let j = i + 1;
      let closed = false;
      while (j < text.length) {
        if (text[j] === "\\") {
          j += 2;
          continue;
        }
        if (text[j] === "'" && (j + 1 === text.length || /[\s)\]}.,:;!?]/.test(text[j + 1]))) {
          closed = true;
          j += 1;
          break;
        }
        j += 1;
      }
      if (closed) {
        flushPlain(i);
        segments.push({ text: text.slice(i, j), protected: true });
        i = j;
        plainStart = i;
        continue;
      }
    }

    i += 1;
  }

  flushPlain(text.length);
  return segments;
}

function loadRegistry(membersPath = path.join(__dirname, "members.json")) {
  const raw = fs.readFileSync(membersPath, "utf8");
  const members = JSON.parse(raw);
  if (!Array.isArray(members) || members.length === 0) {
    throw new Error(`Invalid members registry at ${membersPath}`);
  }

  const byToken = new Map();
  for (const member of members) {
    const handleKey = normalizeToken(member.handle);
    if (!handleKey) {
      throw new Error(`Member missing valid handle in ${membersPath}`);
    }
    byToken.set(handleKey, member);
    for (const alias of member.aliases || []) {
      const aliasKey = normalizeToken(alias);
      if (aliasKey) {
        byToken.set(aliasKey, member);
      }
    }
  }

  function formatValidHandles({ postersOnly = false } = {}) {
    return members
      .filter((m) => !postersOnly || m.canPost !== false)
      .map((m) => {
        const aliases = (m.aliases || []).join(", ");
        return aliases ? `${m.handle} (${aliases})` : m.handle;
      })
      .join(", ");
  }

  function suggestHandles(token, { postersOnly = false } = {}) {
    if (!token) {
      return [];
    }
    const candidates = members.filter((m) => !postersOnly || m.canPost !== false);
    const scored = [];
    for (const member of candidates) {
      const keys = [
        normalizeToken(member.handle),
        ...(member.aliases || []).map(normalizeToken),
        normalizeToken(member.displayName).replace(/\s+/g, "-"),
        normalizeToken(member.displayName).replace(/\s+/g, "")
      ].filter(Boolean);

      let best = Infinity;
      for (const key of keys) {
        if (key.startsWith(token) || token.startsWith(key) || key.includes(token)) {
          best = Math.min(best, 1);
        }
        best = Math.min(best, levenshtein(token, key));
      }
      if (best <= 3) {
        scored.push({ handle: member.handle, score: best });
      }
    }
    scored.sort((a, b) => a.score - b.score);
    return scored.slice(0, 2).map((s) => s.handle);
  }

  function resolveMember(rawHandle, { requirePoster = false, fieldName = "handle" } = {}) {
    const token = normalizeToken(rawHandle);
    if (!token) {
      throw new ValidationError(
        `Missing ${fieldName}. Valid handles: ${formatValidHandles({ postersOnly: requirePoster })}.`
      );
    }

    const member = byToken.get(token);
    if (!member) {
      const suggestions = suggestHandles(token, { postersOnly: requirePoster });
      const didYouMean = suggestions.length > 0 ? ` Did you mean ${suggestions.join(" or ")}?` : "";
      throw new ValidationError(
        `Unknown ${fieldName} "@${token}".${didYouMean} Valid handles: ${formatValidHandles({ postersOnly: requirePoster })}.`
      );
    }

    if (requirePoster && member.canPost === false) {
      throw new ValidationError(
        `"${member.handle}" cannot be used as ${fieldName}. Valid handles: ${formatValidHandles({ postersOnly: true })}.`
      );
    }

    return member;
  }

  function extractAndExpandMentions(text, { excludeHandle = null, ignoreUnknown = false } = {}) {
    if (typeof text !== "string") {
      throw new ValidationError("Message text must be a string.");
    }
    const mentions = [];
    const seen = new Set();
    const segments = splitProtectedSegments(text);

    const expandedSegments = segments.map((seg) => {
      if (seg.protected) {
        return seg.text;
      }
      // Match @mentions at start of segment or after a non-word character so emails (e.g. a@b.com) are ignored.
      return seg.text.replace(/(^|[^a-zA-Z0-9_])@([a-zA-Z0-9_-]+)/g, (full, prefix, rawName) => {
        let member;
        try {
          member = resolveMember(`@${rawName}`, { requirePoster: false, fieldName: "mention" });
        } catch (err) {
          if (ignoreUnknown) {
            return full;
          }
          throw err;
        }
        if (member.handle !== excludeHandle && !seen.has(member.handle)) {
          seen.add(member.handle);
          mentions.push(member.handle);
        }
        return `${prefix}${member.handle}`;
      });
    });

    return { text: expandedSegments.join(""), mentions };
  }

  function listMembers() {
    return members.map((m) => ({
      handle: m.handle,
      displayName: m.displayName,
      role: m.role,
      aliases: [...(m.aliases || [])],
      canPost: m.canPost !== false
    }));
  }

  return {
    members,
    resolveMember,
    extractAndExpandMentions,
    listMembers,
    formatValidHandles
  };
}

module.exports = {
  ValidationError,
  loadRegistry,
  normalizeToken,
  splitProtectedSegments
};
