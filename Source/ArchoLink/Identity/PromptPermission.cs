using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using ArchoLink.Mcp;
using Verse;

namespace ArchoLink.Identity
{
    /// <summary>What the player has allowed for behavior-changing prompts right now (issue #49).</summary>
    public enum PromptChoice
    {
        /// <summary>Every behavior-changing prompt waits for the player's answer in a notice.</summary>
        Ask,
        /// <summary>Allowed until the current game session ends (quit to the menu, load another save, or restart).</summary>
        Session,
        /// <summary>Allowed until the player revokes it in the mod settings. Saved in the mod settings, not the save.</summary>
        Always,
    }

    /// <summary>One behavior-changing prompt, for the recent-prompts list in the mod settings.</summary>
    public class PromptRecord
    {
        public DateTime Time;
        public string Summary;
        public string Text;
        public string Status;
    }

    /// <summary>
    /// The permission gate for behavior-changing prompts (issue #49). archolink_boot's answer tells the AI
    /// assistant how to behave (the persona briefing and the System Startup Phase), so before it goes out the
    /// player decides in a notice in the bottom-right corner: Deny this time, Allow this time, Allow this
    /// session or Always allow. Until then the assistant gets a neutral answer, and tool results carry no
    /// persona line it hasn't been allowed to see.
    ///
    /// Threads: <see cref="Gate"/> and <see cref="Header"/> run on the MCP server's threads; the decisions and
    /// the windows run on the main thread. All shared state is behind one lock.
    ///
    /// Why the gate runs on the server thread, after the game thread has built the answer: a request can time
    /// out while its work is still queued for the game thread. Spending a one-time approval only here, when the
    /// answer is actually being returned, means a timed-out call never uses it up.
    /// </summary>
    public static class PromptPermission
    {
        const int MaxRecent = 10;

        /// <summary>The first line of tool results while the player's answer waits to be picked up.</summary>
        public const string PickupLine =
            "ArchoLink: the player answered your briefing request in the game. Call archolink_boot now.";

        /// <summary>The first line of tool results when the persona changed but the new briefing isn't allowed yet.</summary>
        public const string UpdateLine =
            "ArchoLink has an updated briefing for this game. Call archolink_boot to ask for it; the player decides " +
            "whether it is sent.";

        sealed class Pending
        {
            public JsonObject Payload;
            public string Text;
            public string Header;
            public int Load;
            public PromptRecord Record;
        }

        static readonly object gate = new object();
        static Pending pending;      // waiting for the player's answer
        static Pending approvedOnce; // "Allow this time": sent to the next boot call only
        static int sessionLoad = -1; // "Allow this session" for this load number
        static string deliveredHeader; static int deliveredLoad = -1; // the persona line the AI has been briefed on
        static string deniedHeader; static int deniedLoad = -1;       // "Deny this time" for this prompt
        static int pickupLoad = -1;  // the player answered; the AI should call boot again
        static readonly List<PromptRecord> recent = new List<PromptRecord>();

        static bool AlwaysAllowed => ArchoLinkMod.Settings?.alwaysAllowPrompts ?? false;

        /// <summary>The current choice for this game session. Any thread.</summary>
        public static PromptChoice Choice
        {
            get
            {
                if (AlwaysAllowed) return PromptChoice.Always;
                lock (gate) return sessionLoad == IdentityRuntime.LoadNumber ? PromptChoice.Session : PromptChoice.Ask;
            }
        }

        /// <summary>The prompt waiting for an answer, as the exact text the AI would receive, or null. Any thread.</summary>
        public static string PendingText
        {
            get { lock (gate) return pending?.Load == IdentityRuntime.LoadNumber ? pending.Text : null; }
        }

        public static string PendingSummary
        {
            get { lock (gate) return pending?.Record.Summary; }
        }

        /// <summary>Newest first. A copy, safe to draw from.</summary>
        public static List<PromptRecord> Recent
        {
            get { lock (gate) return recent.ToList(); }
        }

        // ---- MCP side (server threads) ----

        /// <summary>
        /// Decides what archolink_boot returns: the full answer when the player allowed it, otherwise a neutral
        /// answer, raising the notice the first time a prompt waits. Answers with no behavior instructions
        /// (main menu, identity not allowed) pass through.
        /// </summary>
        public static JsonNode Gate(JsonNode answer)
        {
            if (!(answer is JsonObject full)) return answer;
            string mode = (string)full["mode"];
            if (mode == "offline" || mode == "no_consent") return full;

            int load = IdentityRuntime.LoadNumber;
            string header = Personas.PersonaRuntime.Header;
            string summary = Summary(full);
            lock (gate)
            {
                if (AlwaysAllowed || sessionLoad == load)
                {
                    Delivered(header, load);
                    Remember(summary, full.ToJsonString(McpServer.Pretty), AlwaysAllowed ? "sent (Always allow)" : "sent (Allow this session)");
                    return full;
                }

                Pending once = approvedOnce;
                approvedOnce = null;
                if (once != null && once.Load == load)
                {
                    // Exactly what the player reviewed, to exactly one call (the lock makes this one-time).
                    Delivered(once.Header, load);
                    once.Record.Status = "sent once (Allow this time)";
                    return once.Payload;
                }

                if (deniedLoad == load && deniedHeader == header)
                {
                    pickupLoad = -1;
                    return Neutral("permission_denied",
                        "The player chose not to send ArchoLink's behavior instructions (persona and startup briefing) " +
                        "this time. Speak in a plain, neutral, helpful voice. The game tools work as usual. Don't ask " +
                        "about it; the player can change it in ArchoLink's mod settings.");
                }

                if (pending == null || pending.Load != load || pending.Header != header)
                {
                    if (pending != null) pending.Record.Status = "replaced by a newer prompt";
                    string text = full.ToJsonString(McpServer.Pretty);
                    pending = new Pending
                    {
                        Payload = full, Text = text, Header = header, Load = load,
                        Record = Remember(summary, text, "waiting for your answer"),
                    };
                    MainThread.Post(Window_PromptPermission.Open);
                }
                return Neutral("awaiting_permission",
                    "ArchoLink wants to send you behavior instructions (persona and startup briefing), and the player " +
                    "is deciding in the game. Until then, speak in a plain, neutral, helpful voice; the game tools work " +
                    "as usual. A tool result will tell you when to call archolink_boot again.");
            }
        }

        /// <summary>
        /// The first line for tool results, given the persona line (or null). Never a persona line the player
        /// hasn't allowed for this session. Any thread.
        /// </summary>
        public static string Header(string personaHeader)
        {
            int load = IdentityRuntime.LoadNumber;
            lock (gate)
            {
                if (pickupLoad == load) return PickupLine;
                if (personaHeader == null) return null;
                if (AlwaysAllowed || sessionLoad == load) return personaHeader;
                if (deliveredLoad == load && deliveredHeader == personaHeader) return personaHeader;
                if (deniedLoad == load && deniedHeader == personaHeader) return null;
                if (pending != null && pending.Load == load) return null; // already asked; the notice is open
                return UpdateLine;
            }
        }

        static void Delivered(string header, int load)
        {
            deliveredHeader = header;
            deliveredLoad = load;
            pickupLoad = -1;
        }

        static JsonObject Neutral(string mode, string briefing) => new JsonObject
        {
            ["persona"] = "ArchoLink",
            ["mode"] = mode,
            ["briefing"] = briefing,
            ["data_rule"] = Personas.PersonaRuntime.DataRule,
        };

        static string Summary(JsonObject full)
        {
            string persona = (string)full["persona"];
            if ((string)full["mode"] == "neutral" || persona == null) return "System Startup Phase (personas off)";
            string label = (string)full["stage_label"];
            return $"{persona}, stage {full["stage"]}" + (label != null ? $" ({label})" : "") + ", with the System Startup Phase";
        }

        static PromptRecord Remember(string summary, string text, string status)
        {
            var record = new PromptRecord { Time = DateTime.Now, Summary = summary, Text = text, Status = status };
            recent.Insert(0, record);
            if (recent.Count > MaxRecent) recent.RemoveRange(MaxRecent, recent.Count - MaxRecent);
            return record;
        }

        // ---- The player's answers (main thread) ----

        public static void DenyThisTime() => Answer(p =>
        {
            deniedHeader = p.Header;
            deniedLoad = p.Load;
            p.Record.Status = "denied";
        });

        public static void AllowThisTime() => Answer(p =>
        {
            approvedOnce = p;
            p.Record.Status = "allowed once, waiting for the AI to ask again";
        });

        public static void AllowThisSession() => Answer(p =>
        {
            sessionLoad = p.Load;
            p.Record.Status = "allowed (this session)";
        });

        public static void AlwaysAllow()
        {
            Answer(p => p.Record.Status = "allowed (Always allow)");
            SetAlways(true);
        }

        static void Answer(Action<Pending> apply)
        {
            lock (gate)
            {
                Pending p = pending;
                if (p == null) return;
                pending = null;
                apply(p);
                pickupLoad = p.Load;
            }
        }

        /// <summary>Back to asking every time: ends Always allow, this session's permission and any unused one-time answer.</summary>
        public static void Revoke()
        {
            lock (gate)
            {
                sessionLoad = -1;
                approvedOnce = null;
                deliveredHeader = null;
                deliveredLoad = -1;
                deniedHeader = null;
                deniedLoad = -1;
            }
            SetAlways(false);
            Log.Message("[ArchoLink] Behavior-changing prompts: permission revoked; ArchoLink asks again before sending one.");
        }

        static void SetAlways(bool on)
        {
            if (ArchoLinkMod.Settings == null || ArchoLinkMod.Settings.alwaysAllowPrompts == on) return;
            ArchoLinkMod.Settings.alwaysAllowPrompts = on;
            ArchoLinkMod.Instance?.WriteSettings();
        }
    }
}
