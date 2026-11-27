namespace Lego.Core.Domain
{
    /// <summary>The kind of action the backend/VLM asked for, after parsing the raw message.</summary>
    public enum AssemblyActionType
    {
        None,
        Next,
        Prev,
        ZoomIn,
        ZoomOut,
        RotateLeft,
        RotateRight,
        HighlightCurrent,
        PlacementAllCorrect,
        WrongPieces,
        ToggleIds,
        Chat,
        NeedPhoto
    }

    /// <summary>
    /// A parsed, typed assembly command — the output of <see cref="AssemblyActionParser"/>. Replaces the
    /// stringly-typed message_type switching that used to live in the controller.
    /// </summary>
    public sealed class ParsedAction
    {
        public AssemblyActionType Type;
        public int Step;
        public bool IsComplete;
        public string Feedback;
        public WrongPieceData[] WrongPieces;
        public string[] MissingPieces;   // pieces absent from the physical build (placement/verify path)
        public int Confidence;           // VLM self-reported confidence 1-10 (0 = unknown)
    }

    /// <summary>
    /// A pure mirror of the backend chat-action message, mapped from the provider DTO in Infrastructure
    /// so the parser (and its tests) never depend on UnityEngine networking or the provider type.
    /// </summary>
    public sealed class BackendMessageContent
    {
        public string MessageType;
        public bool IsComplete;
        public int Step;
        public string Feedback;
        public WrongPieceData[] WrongPieces;
        public string[] MissingPieces;   // pieces absent from the physical build (placement/verify path)
        public int Confidence;           // VLM self-reported confidence 1-10 (0 = unknown)
    }
}
