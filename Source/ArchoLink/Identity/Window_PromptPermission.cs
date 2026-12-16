using RimWorld;
using UnityEngine;
using Verse;

namespace ArchoLink.Identity
{
    /// <summary>
    /// The notice in the bottom-right corner that asks before a behavior-changing prompt goes to the AI
    /// assistant (issue #49). It doesn't pause the game or block clicks elsewhere, so the player can keep
    /// playing and answer when ready. It closes itself once the prompt is answered.
    /// </summary>
    public class Window_PromptPermission : Window
    {
        const float EdgeGap = 12f;
        const float BottomBar = 40f; // keep clear of RimWorld's bottom button bar

        public override Vector2 InitialSize => new Vector2(460f, 236f);

        public Window_PromptPermission()
        {
            forcePause = false;
            preventCameraMotion = false;
            absorbInputAroundWindow = false;
            closeOnClickedOutside = false;
            closeOnCancel = false;
            closeOnAccept = false;
            doCloseX = false;
            draggable = true;
            soundAppear = SoundDefOf.LetterArrive;
        }

        /// <summary>Opens the notice if a prompt is waiting and it isn't open yet. Main thread.</summary>
        public static void Open()
        {
            if (Current.ProgramState != ProgramState.Playing || PromptPermission.PendingText == null) return;
            if (!Find.WindowStack.IsOpen<Window_PromptPermission>())
                Find.WindowStack.Add(new Window_PromptPermission());
        }

        protected override void SetInitialSizeAndPosition()
        {
            Vector2 size = InitialSize;
            windowRect = new Rect(Mathf.Round(UI.screenWidth - size.x - EdgeGap),
                                  Mathf.Round(UI.screenHeight - size.y - BottomBar - EdgeGap), size.x, size.y);
        }

        public override void DoWindowContents(Rect inRect)
        {
            string text = PromptPermission.PendingText;
            if (text == null) { Close(doCloseSound: false); return; }

            Text.Font = GameFont.Small;
            GUI.color = ColorLibrary.Gold;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 24f), "ArchoLink wants to change your AI's behavior");
            GUI.color = Color.white;

            string body = "Before it goes out, choose whether your AI assistant gets these instructions: " +
                          $"{PromptPermission.PendingSummary}. Nothing is sent until you choose.";
            Widgets.Label(new Rect(0f, 28f, inRect.width, 60f), body);

            float y = inRect.height - 3 * 32f - 8f;
            if (Widgets.ButtonText(new Rect(0f, y, inRect.width, 28f), "View the exact prompt"))
                Find.WindowStack.Add(new Dialog_PromptText("The prompt your AI assistant would receive", text));

            float w = (inRect.width - 8f) / 2f;
            y += 34f;
            if (Widgets.ButtonText(new Rect(0f, y, w, 28f), "Deny this time"))
            {
                PromptPermission.DenyThisTime();
                Close();
            }
            if (Widgets.ButtonText(new Rect(w + 8f, y, w, 28f), "Allow this time"))
            {
                PromptPermission.AllowThisTime();
                Close();
            }
            y += 32f;
            if (Widgets.ButtonText(new Rect(0f, y, w, 28f), "Allow this session"))
            {
                PromptPermission.AllowThisSession();
                Close();
            }
            if (Widgets.ButtonText(new Rect(w + 8f, y, w, 28f), "Always allow"))
            {
                PromptPermission.AlwaysAllow();
                Messages.Message("ArchoLink: behavior prompts are always allowed now. You can revoke this in Options > " +
                                 "Mod settings > ArchoLink.", MessageTypeDefOf.NeutralEvent, historical: false);
                Close();
            }
        }
    }

    /// <summary>A read-only, scrollable view of a prompt's exact text, with a copy button.</summary>
    public class Dialog_PromptText : Window
    {
        readonly string title;
        readonly string text;
        Vector2 scroll;

        public override Vector2 InitialSize => new Vector2(720f, 600f);

        public Dialog_PromptText(string title, string text)
        {
            this.title = title;
            this.text = text ?? "";
            doCloseX = true;
            closeOnClickedOutside = true;
            absorbInputAroundWindow = true;
        }

        public override void DoWindowContents(Rect inRect)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, inRect.width - 30f, 32f), title);
            Text.Font = GameFont.Small;

            float buttonsTop = inRect.height - 34f;
            var outRect = new Rect(0f, 40f, inRect.width, buttonsTop - 48f);
            float height = Text.CalcHeight(text, outRect.width - 16f);
            var view = new Rect(0f, 0f, outRect.width - 16f, Mathf.Max(height, outRect.height));
            Widgets.BeginScrollView(outRect, ref scroll, view);
            Widgets.Label(new Rect(0f, 0f, view.width, height), text);
            Widgets.EndScrollView();

            if (Widgets.ButtonText(new Rect(0f, buttonsTop, 160f, 32f), "Copy text"))
            {
                GUIUtility.systemCopyBuffer = text;
                Messages.Message("Prompt copied.", MessageTypeDefOf.SilentInput, historical: false);
            }
            if (Widgets.ButtonText(new Rect(inRect.width - 160f, buttonsTop, 160f, 32f), "Close"))
                Close();
        }
    }
}
