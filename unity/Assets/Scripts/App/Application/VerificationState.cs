namespace Lego.Application
{
    /// <summary>Verification lifecycle status (kept int-compatible with the VerifyStateChanged fact).</summary>
    public enum VerifyStatus { Idle = 0, Capturing = 1, AwaitingVlm = 2, Done = 3, Failed = 4 }

    /// <summary>
    /// In-flight placement-verification state made first-class — replaces the monolith's loose
    /// <c>_verifyStartTime</c> float. Lets the UI disable Check while a verify runs and lets the module
    /// time the round-trip. A plain POCO owned by VerificationModule.
    /// </summary>
    public sealed class VerificationState
    {
        public VerifyStatus Status = VerifyStatus.Idle;

        /// <summary>Time.realtimeSinceStartup stamp when a verify fired; -1 when none is in flight.</summary>
        public float StartRealtime = -1f;

        public bool InFlight => Status == VerifyStatus.Capturing || Status == VerifyStatus.AwaitingVlm;
    }
}
