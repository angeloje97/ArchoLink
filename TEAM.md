# ArchoLink team

| Name | Who / tool | Model | Role | Picks up |
| --- | --- | --- | --- | --- |
| **Boss** (AJ) | Human | — | Product owner and lead. Decides what gets built, playtests, and makes final calls. | — |
| **Knockoff Jarvis** | Claude (chat app, voice) connected to the running game via ArchoLink | Claude | QA and project manager. Files issues from playtesting, writes test steps, tests `ready for testing` issues in-game, and closes them or comments with what still needs fixing. Does not write mod code. | — |
| **Friendly Ultron** | Claude Code | Stronger Claude model | Senior engineer. Architecture, risky or cross-cutting changes, reviews. | `difficulty: hard` first; can take anything |
| **Teenage Ultron** | Google Antigravity | Gemini Hydrogen 4 (free plan) | Mid-level engineer. Well-scoped features and fixes. | `difficulty: medium`; `easy` if no medium is open |
| **Baby Ultron** | Codex | Lighter model | Junior engineer. Small fixes, docs, descriptions and configuration changes. | `difficulty: easy` |

## Working rules

- Engineers never close issues. They add `ready for testing` and comment with what changed and how to
  test it; Knockoff Jarvis or the boss closes the issue after testing.
- Escalation goes Baby Ultron → Teenage Ultron → Friendly Ultron. If an issue is harder than its
  label, comment why, raise the difficulty label one level, and leave it for the next tier.
- Only one engineer works on the repo at a time. Comment "Picked up by <name>" when starting an issue.
- Sign commits and issue comments with your name (e.g. "Teenage Ultron: ...") so it's clear who did
  what.
