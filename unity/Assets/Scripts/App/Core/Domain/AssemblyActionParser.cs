namespace Lego.Core.Domain
{
    /// <summary>
    /// Pure routing function: a backend message → a typed <see cref="ParsedAction"/>. Encapsulates the
    /// rules that used to be buried in AssemblyStepController.HandleAssemblyAction:
    ///   • wrong_pieces present  → WrongPieces  (even when is_complete == false — still reproduce + fix)
    ///   • not complete          → None         (ignore intermediate streaming)
    ///   • "placement"           → PlacementAllCorrect (advance)
    ///   • "check" / "next"      → Next
    ///   • "current step"/default→ HighlightCurrent
    /// No UnityEngine dependency, so it is unit-tested with fixture messages.
    /// </summary>
    public static class AssemblyActionParser
    {
        public static ParsedAction Parse(BackendMessageContent m)
        {
            if (m == null) return new ParsedAction { Type = AssemblyActionType.None };

            // Placement correction runs BEFORE the is_complete guard — a misplaced-piece report arrives
            // with is_complete == false and must still be reproduced and corrected.
            if (m.WrongPieces != null && m.WrongPieces.Length > 0)
            {
                return new ParsedAction
                {
                    Type = AssemblyActionType.WrongPieces,
                    Step = m.Step,
                    Feedback = m.Feedback,
                    IsComplete = m.IsComplete,
                    WrongPieces = m.WrongPieces,
                    MissingPieces = m.MissingPieces,
                    Confidence = m.Confidence
                };
            }

            // need_photo is an actionable verify-gate reply (the server has no stored image yet). It arrives
            // with is_complete == false but is NOT intermediate streaming — handle it BEFORE the streaming
            // guard so it isn't dropped. The client shows the feedback, prompting a capture.
            if ((m.MessageType ?? "") == "need_photo")
                return new ParsedAction { Type = AssemblyActionType.NeedPhoto, Step = m.Step, Feedback = m.Feedback,
                                          MissingPieces = m.MissingPieces, Confidence = m.Confidence };

            if (!m.IsComplete)
                return new ParsedAction { Type = AssemblyActionType.None, Step = m.Step, Feedback = m.Feedback,
                                          MissingPieces = m.MissingPieces, Confidence = m.Confidence };

            // Switch on the RAW message_type, exactly as the monolith's HandleAssemblyAction did
            // (case-sensitive, no trim) — keep this a behavior-preserving extraction. The backend emits
            // canonical lowercase strings; if case/whitespace hardening is ever wanted, do it deliberately
            // here AND in the backend so the two stay in lockstep.
            AssemblyActionType type;
            switch (m.MessageType ?? "")
            {
                case "check":
                case "next":         type = AssemblyActionType.Next;               break;
                case "prev":         type = AssemblyActionType.Prev;               break;
                case "zoom in":      type = AssemblyActionType.ZoomIn;             break;
                case "zoom out":     type = AssemblyActionType.ZoomOut;            break;
                case "rotate left":  type = AssemblyActionType.RotateLeft;         break;
                case "rotate right": type = AssemblyActionType.RotateRight;        break;
                case "toggle ids":   type = AssemblyActionType.ToggleIds;          break;
                case "chat":         type = AssemblyActionType.Chat;               break;
                case "placement":    type = AssemblyActionType.PlacementAllCorrect; break;
                default:             type = AssemblyActionType.HighlightCurrent;   break; // "current step" + unknown
            }

            return new ParsedAction { Type = type, Step = m.Step, Feedback = m.Feedback, IsComplete = true,
                                      MissingPieces = m.MissingPieces, Confidence = m.Confidence };
        }
    }
}
