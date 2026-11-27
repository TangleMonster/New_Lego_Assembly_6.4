using UnityEngine;

/// <summary>
/// Single source of truth for the backend server address. Create one asset via
/// Assets -> Create -> Lego -> Server Config and assign it to every component
/// that talks to the server (CustomBackendProvider, AssemblyStepController,
/// ImageUploader, ScreenshotCapture, DebugMonitor).
///
/// Switch environments by editing <see cref="host"/> only:
///   • "localhost"      — Editor / Quest Link (server runs on the same PC)
///   • "192.168.x.x"    — on-device APK (server runs on a separate PC on the LAN)
/// </summary>
[CreateAssetMenu(menuName = "Lego/Server Config", fileName = "ServerConfig")]
public sealed class ServerConfig : ScriptableObject
{
    [Tooltip("Server host without scheme or port. 'localhost' for Editor/Quest Link; LAN IP (e.g. 192.168.0.209) for on-device APK.")]
    [SerializeField] private string host = "localhost";

    [Tooltip("Server port.")]
    [SerializeField] private int port = 8000;

    // Runtime-only overrides set by UDP server discovery on device (remote deployment: the server PC's LAN IP
    // AND port are unknown until we find them). NOT serialized — they never write back to the asset and reset
    // to the inspector defaults on domain reload / app relaunch. Every consumer reads HttpUrl/WsUrl per-call,
    // so setting these re-points ALL of them (gateway, uploader, screenshot, voice, chat WS, study logger, debug).
    [System.NonSerialized] private string _runtimeHost;
    [System.NonSerialized] private int _runtimePort;   // 0 = use the serialized default

    /// <summary>The effective host — the runtime discovery override if set, otherwise the inspector default.</summary>
    public string Host => string.IsNullOrEmpty(_runtimeHost) ? host : _runtimeHost;

    /// <summary>The effective port — the runtime discovery override if set, otherwise the inspector default.</summary>
    public int Port => _runtimePort > 0 ? _runtimePort : port;

    /// <summary>The runtime discovery override currently in effect, or null when using the inspector default.</summary>
    public string RuntimeHost => _runtimeHost;

    /// <summary>Override the host at runtime (from UDP server discovery) without touching the serialized asset.
    /// Pass null/empty to clear back to the inspector default.</summary>
    public void SetRuntimeHost(string h) => _runtimeHost = string.IsNullOrWhiteSpace(h) ? null : h.Trim();

    /// <summary>Override the port at runtime (from UDP server discovery). Pass 0 or an out-of-range value to
    /// clear back to the inspector default.</summary>
    public void SetRuntimePort(int p) => _runtimePort = (p > 0 && p <= 65535) ? p : 0;

    /// <summary>HTTP base URL, e.g. http://localhost:8000 (no trailing slash).</summary>
    public string HttpUrl => $"http://{Host}:{Port}";

    /// <summary>WebSocket base URL, e.g. ws://localhost:8000 (no trailing slash).</summary>
    public string WsUrl => $"ws://{Host}:{Port}";
}
