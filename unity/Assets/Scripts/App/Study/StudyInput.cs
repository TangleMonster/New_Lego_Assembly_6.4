using System;

namespace Lego.Study
{
    /// <summary>Which input modality initiated the action currently being handled.</summary>
    public enum StudySource { Unknown, Button, Gesture, Controller, Voice, Auto, Debug, Remote }

    /// <summary>
    /// Ambient input-source tag for study logging. An input router wraps its bus publish in
    /// <c>using (StudyInput.With(StudySource.Voice)) bus.Publish(...)</c>, and every event logged during that
    /// synchronous dispatch (the cmd/ tap, downstream fact/ and ui/ events) inherits the tag via
    /// <see cref="StudyLog.Event"/>'s src default. The bus is synchronous and single-threaded by contract
    /// (see MessageBus), so a plain static + scoped restore is race-free.
    /// </summary>
    public static class StudyInput
    {
        public static StudySource Current = StudySource.Unknown;

        /// <summary>Lowercase wire name of <see cref="Current"/> ("button"…"debug"), or null for Unknown.</summary>
        public static string CurrentName => NameOf(Current);

        public static string NameOf(StudySource s)
        {
            switch (s)
            {
                case StudySource.Button:     return "button";
                case StudySource.Gesture:    return "gesture";
                case StudySource.Controller: return "controller";
                case StudySource.Voice:      return "voice";
                case StudySource.Auto:       return "auto";
                case StudySource.Debug:      return "debug";
                case StudySource.Remote:     return "remote";
                default:                     return null;
            }
        }

        /// <summary>Set <see cref="Current"/> for the duration of a using-block; Dispose restores the
        /// previous value, so nested scopes (e.g. voice → auto-advance) unwind correctly.</summary>
        public static Scope With(StudySource s) => new Scope(s);

        public struct Scope : IDisposable
        {
            readonly StudySource _previous;
            bool _disposed;

            internal Scope(StudySource s)
            {
                _previous = Current;
                _disposed = false;
                Current = s;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                Current = _previous;
            }
        }
    }
}
