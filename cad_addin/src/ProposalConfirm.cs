using System;
using Autodesk.AutoCAD.EditorInput;
using HvacAiCadAddin.Pipes;

namespace HvacAiCadAddin.Commands
{
    /// <summary>The user's answer to a proposal: Yes (or Enter), No, or Esc (any other end of the prompt).</summary>
    internal enum ConfirmAnswer
    {
        Yes,
        No,
        Esc
    }

    // Shared preview + Yes/No question of the commands that propose changes (HVACNORM, HVACDUCTLINE, and later
    // the AI bridge, docs/PHASE2_PLAN.md section 3). The preview is drawn as transient graphics, which never touch
    // the drawing, and is removed when the question has been answered. The answer is returned as a ConfirmAnswer
    // so a caller can log it. In test mode (HVACAI_TEST=1) a non-empty HVACAI_TEST_ANSWER (yes, no or esc) answers
    // without a prompt, for headless replay tests; when it is unset the prompt is asked as usual, so the scripted
    // tests that type the answer still work.
    internal static class ProposalConfirm
    {
        internal const string TestAnswerVariable = "HVACAI_TEST_ANSWER";

        /// <summary>
        /// Shows the preview that <paramref name="preview"/> draws, asks <paramref name="message"/> with the keywords
        /// Yes and No (default Yes, Enter accepts) and removes the preview again.
        /// </summary>
        internal static ConfirmAnswer Ask(Editor editor, string message, Action<PipeTransients> preview)
        {
            using (PipeTransients transients = new PipeTransients())
            {
                if (preview != null)
                    preview(transients);

                ConfirmAnswer scripted;
                if (TryTestAnswer(out scripted))
                {
                    TestMode.Log("answer " + ToText(scripted) + " from " + TestAnswerVariable);
                    return scripted;
                }

                PromptKeywordOptions confirm = new PromptKeywordOptions(message);
                confirm.Keywords.Add("Yes");
                confirm.Keywords.Add("No");
                confirm.Keywords.Default = "Yes";
                confirm.AllowNone = true;
                PromptResult answer = editor.GetKeywords(confirm);
                if (answer.Status == PromptStatus.None)
                    return ConfirmAnswer.Yes;
                if (answer.Status == PromptStatus.OK)
                    return answer.StringResult == "Yes" ? ConfirmAnswer.Yes : ConfirmAnswer.No;
                return ConfirmAnswer.Esc;
            }
        }

        /// <summary>"yes", "no" or "esc": the answer as the bridge protocol and its log write it.</summary>
        internal static string ToText(ConfirmAnswer answer)
        {
            switch (answer)
            {
                case ConfirmAnswer.Yes:
                    return "yes";
                case ConfirmAnswer.No:
                    return "no";
                default:
                    return "esc";
            }
        }

        internal static bool TryTestAnswer(out ConfirmAnswer answer)
        {
            answer = ConfirmAnswer.Esc;
            if (!TestMode.Enabled)
                return false;
            string text = (Environment.GetEnvironmentVariable(TestAnswerVariable) ?? "").Trim();
            if (text.Length == 0)
                return false;
            if (string.Equals(text, "yes", StringComparison.OrdinalIgnoreCase))
                answer = ConfirmAnswer.Yes;
            else if (string.Equals(text, "no", StringComparison.OrdinalIgnoreCase))
                answer = ConfirmAnswer.No;
            else if (string.Equals(text, "esc", StringComparison.OrdinalIgnoreCase))
                answer = ConfirmAnswer.Esc;
            else
            {
                TestMode.Log("ignored " + TestAnswerVariable + "=" + text + " (expected yes, no or esc)");
                return false;
            }

            return true;
        }
    }
}
