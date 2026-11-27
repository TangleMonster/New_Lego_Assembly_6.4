using System;

namespace Lego.Study
{
    /// <summary>
    /// Client-side mirror of the server's study session record (GET /session/current). Updated ONLY by
    /// <see cref="StudyLoggerView"/>'s poll loop; everything else reads (and subscribes to
    /// <see cref="SessionChanged"/>). All fields are null / false while no session is attached.
    /// </summary>
    public static class StudySession
    {
        public static bool Active { get; private set; }
        public static string SessionId { get; private set; }
        public static string ParticipantId { get; private set; }
        public static string Condition { get; private set; }
        public static string Sequence { get; private set; }
        public static string Segment { get; private set; }
        public static bool RecordAudio { get; private set; }

        /// <summary>Raised after any session field changed (attach, detach, or a field edit mid-session).</summary>
        public static event Action SessionChanged;

        /// <summary>Participant-facing lockdown: an active VR study condition is running, so experimenter-only
        /// actions (model switch, debug toggles, …) must be blocked and logged as violations.</summary>
        public static bool KioskActive => Active && Condition != null && Condition.StartsWith("vr_", StringComparison.Ordinal);

        /// <summary>Log a blocked / out-of-protocol action as "violation/&lt;action&gt;".</summary>
        public static void LogViolation(string action, string detail = null)
            => StudyLog.Event("violation/" + action, data: detail != null ? StudyLog.Kv("detail", detail) : null);

        /// <summary>StudyLoggerView ONLY. Applies the polled server record; returns true (and raises
        /// <see cref="SessionChanged"/>) when anything actually changed, so the caller can log attach/detach.</summary>
        internal static bool Apply(bool active, string sessionId, string participantId, string condition,
                                   string sequence, string segment, bool recordAudio)
        {
            bool changed = active != Active || sessionId != SessionId || participantId != ParticipantId
                        || condition != Condition || sequence != Sequence || segment != Segment
                        || recordAudio != RecordAudio;
            if (!changed) return false;

            Active = active;
            SessionId = sessionId;
            ParticipantId = participantId;
            Condition = condition;
            Sequence = sequence;
            Segment = segment;
            RecordAudio = recordAudio;

            try { SessionChanged?.Invoke(); }
            catch (Exception e) { UnityEngine.Debug.LogException(e); }
            return true;
        }
    }
}
