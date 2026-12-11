using RimWorld;
using UnityEngine;
using Verse;

namespace ArchoLink.Identity
{
    /// <summary>
    /// The first-use warning (issue #48 Section 1). It opens when a save that hasn't answered it loads, and
    /// again from ArchoLink's mod settings to change the answer. Continue allows the AI identity (personas
    /// and memories) for this save; Cancel keeps the assistant on a neutral voice with no memories.
    /// It pauses the game while open, like RimWorld's own important dialogs.
    /// </summary>
    public class Dialog_IdentityConsent : Window
    {
        public const string Warning = "⚠ WARNING: This mod can change your AI's behavior.";

        readonly bool firstUse;
        Vector2 scroll;

        public override Vector2 InitialSize => new Vector2(640f, 520f);

        public Dialog_IdentityConsent(bool firstUse)
        {
            this.firstUse = firstUse;
            forcePause = true;
            absorbInputAroundWindow = true;
            closeOnClickedOutside = false;
            // On first use the player has to choose; when changing it later, closing keeps the old answer.
            doCloseX = !firstUse;
            closeOnCancel = !firstUse;
            closeOnAccept = false;
        }

        public override void DoWindowContents(Rect inRect)
        {
            Text.Font = GameFont.Medium;
            GUI.color = ColorLibrary.Gold;
            float warningHeight = Text.CalcHeight(Warning, inRect.width);
            Widgets.Label(new Rect(0f, 0f, inRect.width, warningHeight), Warning);
            GUI.color = Color.white;
            Text.Font = GameFont.Small;

            float buttonsTop = inRect.height - 40f;
            var textRect = new Rect(0f, warningHeight + 12f, inRect.width, buttonsTop - warningHeight - 20f);
            string body = Body();
            float bodyHeight = Text.CalcHeight(body, textRect.width - 16f);
            var view = new Rect(0f, 0f, textRect.width - 16f, Mathf.Max(bodyHeight, textRect.height));
            Widgets.BeginScrollView(textRect, ref scroll, view);
            Widgets.Label(new Rect(0f, 0f, view.width, bodyHeight), body);
            Widgets.EndScrollView();

            float w = (inRect.width - 12f) / 2f;
            if (Widgets.ButtonText(new Rect(0f, buttonsTop, w, 38f), "Cancel"))
            {
                IdentityRuntime.SetConsent(IdentityConsent.Declined);
                Messages.Message("ArchoLink: your AI assistant keeps a neutral voice and no memories in this colony. " +
                                 "You can change this in Options > Mod settings > ArchoLink.", MessageTypeDefOf.NeutralEvent, historical: false);
                Close();
            }
            if (Widgets.ButtonText(new Rect(w + 12f, buttonsTop, w, 38f), "Continue"))
            {
                IdentityRuntime.SetConsent(IdentityConsent.Allowed);
                Close();
            }
        }

        string Body()
        {
            string current = firstUse ? "" :
                $"\n\nYour current choice for this colony: {(IdentityRuntime.Consent == IdentityConsent.Allowed ? "Continue (allowed)" : "Cancel (not allowed)")}.";
            return
                "ArchoLink gives your AI assistant an identity inside this game. With it, the assistant may:\n" +
                "  • speak as an ArchoLink persona that changes as your colony's story unfolds;\n" +
                "  • develop preferences;\n" +
                "  • remember events, people and your goals, and use those memories to shape what it says and does later.\n\n" +
                "Where memories live: ArchoLink's memories are stored inside this RimWorld save, and you can view, forget " +
                "or clear them in Options > Mod settings > ArchoLink. Your AI app may also keep its own separate memory. " +
                "ArchoLink can't see, manage or erase that memory; use the app's own settings for it.\n\n" +
                "Continue: allow this for this colony (this save only; other saves ask again).\n" +
                "Cancel: your assistant keeps a plain, neutral voice and ArchoLink records no memories. Its tools still work.\n\n" +
                "You can change your choice later in Options > Mod settings > ArchoLink." + current;
        }
    }
}
