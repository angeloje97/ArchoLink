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

  function extractAndExpandMentions(text) {
    if (typeof text !== "string") {
      throw new ValidationError("Message text must be a string.");
    }
    const mentions = [];
    const seen = new Set();
    // Match @mentions at start of string or after a non-word character so emails (e.g. a@b.com) are ignored.
    const expandedText = text.replace(/(^|[^a-zA-Z0-9_])@([a-zA-Z0-9_-]+)/g, (full, prefix, rawName) => {
      const member = resolveMember(`@${rawName}`, { requirePoster: false, fieldName: "mention" });
      if (!seen.has(member.handle)) {
        seen.add(member.handle);
        mentions.push(member.handle);
      }
      return `${prefix}${member.handle}`;
    });

    return { text: expandedText, mentions };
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
  normalizeToken
};
