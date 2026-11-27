using System;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// LAN auto-discovery of the VLM server's IP+port for REMOTE deployment: the server PC sits on the
/// participant's home WiFi with an unknown, DHCP-assigned address, so the shipped APK can't hard-code it. The
/// client broadcasts a small UDP probe carrying a per-attempt nonce; the server (server.py's discovery
/// listener) unicast-replies its IP + HTTP port, SIGNED with HMAC-SHA256 over a shared secret. We authenticate
/// the reply before trusting it, then push host+port into <see cref="ServerConfig"/> (which re-points every
/// HTTP/WS consumer — they all read HttpUrl/WsUrl per-call).
///
/// AUTH: the shared secret is embedded in both the APK and the server. It is obfuscation-grade, not
/// cryptographic secrecy (a decompiler recovers it) — but it stops accidental cross-talk from other services
/// and any LAN peer that doesn't know the secret from impersonating the server (which would MITM all VLM
/// traffic, including uploaded camera frames). The nonce makes recorded replies non-replayable within a run.
///
/// A plain static helper (no MonoBehaviour) — <see cref="Lego.Composition.CompositionRoot"/> drives it: it
/// applies the cached endpoint synchronously at boot (fast path) and retries <see cref="DiscoverAsync"/> in
/// the background until a server answers. The blocking socket work runs on a thread-pool thread via Task.Run,
/// so the Unity main thread never stalls; the awaiting continuation resumes on the main thread.
/// </summary>
public static class ServerDiscovery
{
    // Wire protocol v1 (must match server.py). Client → broadcast "LEGO_DISCOVER_V1|<nonce>" on DiscoveryPort.
    const string ProbeMagic = "LEGO_DISCOVER_V1";
    // Server → unicast JSON {"service","ip","http_port","nonce","auth"}; auth = hex HMAC-SHA256(secret, "nonce|ip|http_port").
    const string ServiceTag = "lego-vlm-server";
    // Shared HMAC secret — MUST be byte-identical to server.py's _DISCOVERY_SECRET. Obfuscation-grade (see class doc).
    const string SharedSecret = "LEGO_AR_DISCO_2026_v1_9f2ac41b";

    // Last-known-good endpoint ("host:port"), cached so a relaunch targets the server immediately (before
    // discovery finishes) and a brief server/WiFi outage doesn't strand the app. Lives in persistentDataPath.
    static string CacheFile => Path.Combine(Application.persistentDataPath, "server_host.txt");

    /// <summary>An authenticated discovery result. <see cref="Found"/> is false for the "no server" sentinel.</summary>
    public struct DiscoveryResult
    {
        public string Host;
        public int HttpPort;   // 0 when the server didn't advertise a usable port (client keeps its default)
        public bool Found => !string.IsNullOrEmpty(Host);
    }

    [Serializable] class DiscoveryReply
    {
        public string service; public string ip; public int http_port; public string nonce; public string auth;
    }

    // ─────────────────────── cache ───────────────────────

    /// <summary>Load the cached "host[:port]" endpoint from a previous successful discovery.</summary>
    public static bool TryLoadCache(out string host, out int port)
    {
        host = null; port = 0;
        try
        {
            if (!File.Exists(CacheFile)) return false;
            string s = File.ReadAllText(CacheFile).Trim();
            if (string.IsNullOrEmpty(s)) return false;
            int idx = s.LastIndexOf(':');
            if (idx > 0 && int.TryParse(s.Substring(idx + 1), out int p) && p > 0 && p <= 65535)
            { host = s.Substring(0, idx); port = p; }
            else
            { host = s; }   // legacy host-only cache — port stays at the serialized default
            return !string.IsNullOrEmpty(host);
        }
        catch (Exception e) { Debug.LogWarning($"[ServerDiscovery] cache read failed: {e.Message}"); return false; }
    }

    /// <summary>Persist a freshly discovered endpoint as "host:port" for the next launch. Best-effort.</summary>
    public static void SaveCache(string host, int port)
    {
        if (string.IsNullOrWhiteSpace(host)) return;
        try { File.WriteAllText(CacheFile, port > 0 ? $"{host.Trim()}:{port}" : host.Trim()); }
        catch (Exception e) { Debug.LogWarning($"[ServerDiscovery] cache write failed: {e.Message}"); }
    }

    // ─────────────────────── discovery ───────────────────────

    /// <summary>
    /// Broadcast an authenticated probe and await the server's signed reply. Returns a <see cref="DiscoveryResult"/>
    /// (Found=false if no valid server answered within the budget). Runs the blocking socket loop off the main
    /// thread; safe to await from it.
    /// </summary>
    public static Task<DiscoveryResult> DiscoverAsync(int discoveryPort, int attempts = 6, int perAttemptTimeoutMs = 800)
        => Task.Run(() => DiscoverBlocking(discoveryPort, attempts, perAttemptTimeoutMs));

    static DiscoveryResult DiscoverBlocking(int discoveryPort, int attempts, int perAttemptTimeoutMs)
    {
        IPEndPoint[] targets = BroadcastTargets(discoveryPort);

        for (int attempt = 0; attempt < attempts; attempt++)
        {
            string nonce = Guid.NewGuid().ToString("N");   // fresh per attempt — server echoes it, we verify it
            byte[] probe = Encoding.UTF8.GetBytes(ProbeMagic + "|" + nonce);
            UdpClient udp = null;
            try
            {
                udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
                udp.Client.ReceiveTimeout = perAttemptTimeoutMs;
                foreach (IPEndPoint t in targets)
                    try { udp.Send(probe, probe.Length, t); } catch { /* one interface may reject broadcast */ }

                // Listen until the per-attempt window elapses; ignore non-matching / unauthenticated datagrams,
                // keep the first valid signed server reply that echoes THIS attempt's nonce.
                while (true)
                {
                    IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] data;
                    try { data = udp.Receive(ref remote); }
                    catch (SocketException) { break; }   // ReceiveTimeout (or a Windows ICMP reset) → next attempt

                    DiscoveryResult r = ParseReply(data, remote, nonce);
                    if (r.Found)
                    {
                        Debug.Log($"[ServerDiscovery] server found at {r.Host}:{r.HttpPort} (attempt {attempt + 1})");
                        return r;
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning($"[ServerDiscovery] attempt {attempt + 1} failed: {e.Message}"); }
            finally { udp?.Dispose(); }
        }
        return default;
    }

    /// <summary>Validate + authenticate a reply datagram. Accepts ONLY a well-formed JSON reply with the right
    /// service tag, our attempt's nonce, and a matching HMAC. The host is the server-reported IP, or — when the
    /// server couldn't resolve its own IP and left it empty — the datagram's source address (still gated by the
    /// HMAC, so an attacker who doesn't know the secret can't get here at all). Loopback is always rejected.</summary>
    static DiscoveryResult ParseReply(byte[] data, IPEndPoint remote, string expectedNonce)
    {
        if (data == null || data.Length == 0) return default;
        string msg;
        try { msg = Encoding.UTF8.GetString(data); } catch { return default; }
        if (string.IsNullOrEmpty(msg) || msg.IndexOf(ServiceTag, StringComparison.Ordinal) < 0) return default;

        DiscoveryReply r;
        try { r = JsonUtility.FromJson<DiscoveryReply>(msg); }
        catch { return default; }   // malformed → reject outright (NO source-IP trust without a valid signed reply)
        if (r == null || r.service != ServiceTag) return default;
        if (string.IsNullOrEmpty(r.nonce) || r.nonce != expectedNonce) return default;   // stale/replayed/not ours

        // Authenticate against the ADVERTISED fields exactly as the server signed them (ip may be empty).
        // Port is stringified invariant so the HMAC input matches Python's f"{HTTP_PORT}" on ANY device locale.
        string advertisedIp = string.IsNullOrWhiteSpace(r.ip) ? "" : r.ip.Trim();
        string portStr = r.http_port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string expected = Hmac($"{r.nonce}|{advertisedIp}|{portStr}");
        if (!FixedTimeEquals(expected, r.auth))
        { Debug.LogWarning("[ServerDiscovery] reply failed HMAC auth — ignoring (possible impostor)."); return default; }

        string host = advertisedIp.Length > 0 ? advertisedIp
                                              : (remote?.Address != null ? remote.Address.ToString() : null);
        if (string.IsNullOrEmpty(host)) return default;
        if (IPAddress.TryParse(host, out IPAddress parsed) && IPAddress.IsLoopback(parsed)) return default;

        int port = (r.http_port > 0 && r.http_port <= 65535) ? r.http_port : 0;
        return new DiscoveryResult { Host = host, HttpPort = port };
    }

    static string Hmac(string message)
    {
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(SharedSecret));
        byte[] mac = h.ComputeHash(Encoding.UTF8.GetBytes(message));
        var sb = new StringBuilder(mac.Length * 2);
        foreach (byte b in mac) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    /// <summary>Length-independent, content-constant-time string compare (avoids leaking the MAC via timing).</summary>
    static bool FixedTimeEquals(string a, string b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        int diff = 0;
        for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }

    // ─────────────────────── broadcast targets ───────────────────────

    /// <summary>Broadcast endpoints to probe: the limited broadcast (255.255.255.255) plus each active IPv4
    /// interface's directed subnet broadcast. The per-interface directed addresses make discovery robust when
    /// the OS would otherwise send the limited broadcast out the wrong interface (Quest often has several).
    /// Falls back to the limited broadcast alone if interface enumeration throws (spotty under IL2CPP).</summary>
    static IPEndPoint[] BroadcastTargets(int port)
    {
        var list = new System.Collections.Generic.List<IPEndPoint> { new IPEndPoint(IPAddress.Broadcast, port) };
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(ua.Address)) continue;
                    IPAddress bcast = DirectedBroadcast(ua.Address, ua.IPv4Mask);
                    if (bcast != null) list.Add(new IPEndPoint(bcast, port));
                }
            }
        }
        catch (Exception e) { Debug.LogWarning($"[ServerDiscovery] interface enumeration failed: {e.Message}"); }
        return list.ToArray();
    }

    /// <summary>unicast | ~mask = the subnet's directed broadcast address.</summary>
    static IPAddress DirectedBroadcast(IPAddress addr, IPAddress mask)
    {
        if (mask == null) return null;
        byte[] a = addr.GetAddressBytes();
        byte[] m = mask.GetAddressBytes();
        if (a.Length != 4 || m.Length != 4) return null;
        var b = new byte[4];
        for (int i = 0; i < 4; i++) b[i] = (byte)(a[i] | (~m[i] & 0xFF));
        return new IPAddress(b);
    }
}
