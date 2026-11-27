using Lego.Core.Domain;

namespace Lego.Core.Ports
{
    /// <summary>Which image a placement verification is checked against.</summary>
    public enum CaptureSource
    {
        /// <summary>The on-device passthrough camera frame (blurry, fast).</summary>
        Camera,
        /// <summary>The server-side metacam composited screenshot (sharp, slower).</summary>
        ServerScreenshot
    }

    /// <summary>Result of a placement verification round-trip (debug fixed-image path).</summary>
    public sealed class VerifyResult
    {
        public string Feedback;
        public int Confidence;
        public WrongPieceData[] WrongPieces;
    }

    /// <summary>Per-step instruction text + structured parts from the server RAG (GET /instructions/{step}),
    /// for the Step-Summary panel. <see cref="Ok"/> is false when the step has no authored instructions.</summary>
    public sealed class StepInstruction
    {
        public bool Ok;
        public int Step;
        public string Document;      // full "Step N.\nParts: …\nInstruction: …" block
        public string Instruction;   // just the descriptive placement text
        public string Orientation;   // shared front/back/left/right frame ("" if none)
        public StepPart[] Parts;
    }

    /// <summary>One authored part of a step (canonical color/name/quantity from the RAG metadata).</summary>
    public sealed class StepPart
    {
        public string Color;
        public string Name;
        public string PartId;
        public int Quantity;
    }
}
