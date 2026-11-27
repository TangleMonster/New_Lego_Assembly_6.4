using Lego.Core.Ports;

namespace Lego.Infrastructure
{
    /// <summary>
    /// <see cref="IRunLogger"/> backed by the static <c>DebugLog</c> — per-run files under
    /// persistentDataPath plus the in-app DebugMonitor event fan-out. A plain class (DebugLog is static),
    /// new-ed once in the composition root and injected into the modules that log round-trips.
    /// </summary>
    public sealed class FileRunLogger : IRunLogger
    {
        public void BeginRun(string label)     => DebugLog.BeginRun(label);
        public void Log(string line)           => DebugLog.Log(line);
        public void EmitRequest(string text)   => DebugLog.EmitRequest(text);
        public void EmitResponse(string text)  => DebugLog.EmitResponse(text);
        public void EndRun(string summary)     => DebugLog.EndRun(summary);
    }
}
