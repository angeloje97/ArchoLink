using System;
using System.Security.Cryptography;
using System.Threading;
using RimWorld;
using UnityEngine;
using Verse;

namespace ArchoLink.Connect
{
    /// <summary>
    /// The connection key (issue #5): a random secret every AI app must send with each request, so other
    /// programs on this PC can't use ArchoLink's tools. It is created on first run, saved in the mod
    /// settings (RimWorld's config folder, not in saves), and handed to AI apps inside the setup prompt.
    ///
    /// The player must not miss it, so:
    /// - a window explains it at startup until the player has copied the setup prompt (or the key) once,
    ///   and again after they make a new key;
    /// - when an app is refused for a missing or old key, a window says so (once per game session), and
    ///   later refusals show a short top-left message (at most once a minute);
    /// - the mod settings page shows the key at the top, with a warning after a refusal.
    /// </summary>
    public static class ConnectionKey
    {
        const int RefusalMessageEveryMs = 60_000;

        static int refusalDialogShown;
        static long lastRefusalMessageTicks;

        static ArchoLinkSettings Settings => ArchoLinkMod.Settings;

        /// <summary>The current key, creating and saving one if there is none yet.</summary>
        public static string Current
        {
            get
            {
                var settings = Settings;
                if (settings == null) return null;
                if (string.IsNullOrEmpty(settings.accessToken))
                {
                    settings.accessToken = Generate();
                    settings.Write();
                }
                return settings.accessToken;
            }
        }

        /// <summary>True once the player has copied the current key (alone or in the setup prompt).</summary>
        public static bool Acknowledged => Settings != null && Settings.acknowledgedToken == Settings.accessToken;

        /// <summary>"al_" plus 32 random bytes in URL-safe Base64: safe to paste into JSON, TOML and shell commands.</summary>
        public static string Generate()
        {
            byte[] bytes = RandomNumberGenerator.GetBytes(32);
            return "al_" + Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>Makes a new key. Every app using the old one is refused from now on.</summary>
        public static void Regenerate()
        {
            Settings.accessToken = Generate();
            Settings.Write();
        }

        /// <summary>Remember that the player has the current key, so the startup window stops appearing.</summary>
        public static void MarkCopied()
        {
            if (Settings == null || Acknowledged) return;
            Settings.acknowledgedToken = Settings.accessToken;
            Settings.Write();
        }

        /// <summary>Copies the setup prompt (with the key) to the clipboard. Main thread only.</summary>
        public static void CopySetupPrompt(int port)
        {
            GUIUtility.systemCopyBuffer = SetupPrompt.Build(port, Current);
            MarkCopied();
            Messages.Message("Setup prompt copied (it includes your connection key). Paste it into your AI app.",
                MessageTypeDefOf.NeutralEvent, historical: false);
        }

        public static void CopyKey()
        {
            GUIUtility.systemCopyBuffer = Current;
            MarkCopied();
            Messages.Message("Connection key copied.", MessageTypeDefOf.NeutralEvent, historical: false);
        }

        /// <summary>"al_Abc1…xyz9": enough to tell keys apart without showing the whole secret.</summary>
        public static string Masked(string key) =>
            string.IsNullOrEmpty(key) || key.Length < 12 ? "(none)" : key.Substring(0, 7) + "…" + key.Substring(key.Length - 4);

        /// <summary>Opens ArchoLink's page under Options > Mod settings.</summary>
        public static void OpenSettings()
        {
            if (ArchoLinkMod.Instance != null)
                Find.WindowStack.Add(new Dialog_ModSettings(ArchoLinkMod.Instance));
        }

        /// <summary>At startup: explain the key until the player has copied it once. Main thread only.</summary>
        public static void ShowStartupNoticeIfNeeded(int port)
        {
            if (Current == null || Acknowledged) return;
            Find.WindowStack.Add(new Dialog_MessageBox(
                "ArchoLink now protects its connection with a key.\n\n" +
                "Your AI apps (Claude, Codex, Antigravity and others) need this key once, or ArchoLink will refuse " +
                "them. The easy way: press \"Copy setup prompt\", paste it into each AI app's chat, and the AI adds " +
                "the key to its own settings for you.\n\n" +
                "You can find the key and the setup prompt any time under Options > Mod settings > ArchoLink.",
                "Copy setup prompt", () => CopySetupPrompt(port),
                "Open ArchoLink settings", OpenSettings,
                "ArchoLink: connection key"));
        }

        /// <summary>
        /// Called by the server (background thread) when it refuses a request for a missing or wrong key.
        /// Shows a window the first time in this game session, then a short message at most once a minute.
        /// </summary>
        public static void ReportRefused(string reason)
        {
            bool firstTime = Interlocked.Exchange(ref refusalDialogShown, 1) == 0;
            long now = DateTime.UtcNow.Ticks;
            long last = Interlocked.Read(ref lastRefusalMessageTicks);
            if (!firstTime && now - last < TimeSpan.FromMilliseconds(RefusalMessageEveryMs).Ticks) return;
            Interlocked.Exchange(ref lastRefusalMessageTicks, now);

            int port = ArchoLinkStartup.Server?.Port ?? ArchoLinkSettings.DefaultPort;
            // Hand the UI work to the main thread without making the HTTP thread wait for it.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    MainThread.Run(() =>
                    {
                        if (firstTime)
                        {
                            Find.WindowStack.Add(new Dialog_MessageBox(
                                $"An AI app tried to connect to ArchoLink, but {reason}, so it was refused.\n\n" +
                                "If that was your AI assistant, give it the key: press \"Copy setup prompt\" and paste it " +
                                "into the app's chat. The AI adds the key to its settings. Then restart the app.\n\n" +
                                "If you don't recognize it, you can ignore this: nothing was changed.",
                                "Copy setup prompt", () => CopySetupPrompt(port),
                                "Close", null,
                                "ArchoLink: connection refused"));
                        }
                        else
                        {
                            Messages.Message($"ArchoLink: refused an AI app ({reason}). Give it a new setup prompt from the mod settings.",
                                MessageTypeDefOf.CautionInput, historical: false);
                        }
                        return true;
                    }, requireColony: false, timeoutMs: 30_000);
                }
                catch (Exception e)
                {
                    Log.Warning("[ArchoLink] Could not show the refused-connection notice: " + e.Message);
                }
            });
        }
    }
}
