using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ProximusBridge.Models;

namespace ProximusBridge.Core;

public sealed class DiscoveryManager : IDisposable
{
    public const int DiscoveryPort = 47555;
    public const int DefaultHttpPort = 47556;

    private readonly ConfigRepository _repo;
    private readonly Func<int> _httpPortProvider;
    private readonly ConcurrentDictionary<string, PeerDevice> _discovered = new();

    private UdpClient? _listener;
    private CancellationTokenSource? _cts;

    public event Action<List<PeerDevice>>? PeersChanged;

    public DiscoveryManager(ConfigRepository repo, Func<int> httpPortProvider)
    {
        _repo = repo;
        _httpPortProvider = httpPortProvider;
    }

    public void Start()
    {
        Stop();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _ = Task.Run(() => ListenLoopAsync(ct), ct);
        _ = Task.Run(() => BeaconLoopAsync(ct), ct);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Close(); } catch { }
        try { _listener?.Dispose(); } catch { }
        _listener = null;
        try { _cts?.Dispose(); } catch { }
        _cts = null;
    }

    public void Dispose() => Stop();

    public void TriggerProbe()
    {
        _ = Task.Run(() =>
        {
            SendProbe();
            SendBeacon();
        });
    }

    public void NotifyManualListChanged() => EmitCombinedPeers();

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        try
        {
            var udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.EnableBroadcast = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            _listener = udp;

            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult res;
                try
                {
                    res = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    if (ct.IsCancellationRequested) break;
                    continue;
                }

                try
                {
                    var text = Encoding.UTF8.GetString(res.Buffer);
                    using var doc = JsonDocument.Parse(text);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("app", out var appEl) || appEl.GetString() != "ProximusBridge")
                        continue;

                    if (root.TryGetProperty("probe", out var probeEl) && probeEl.ValueKind == JsonValueKind.True)
                    {
                        SendBeacon();
                        continue;
                    }

                    string peerId = root.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(peerId) || peerId == _repo.Data.Settings.DeviceId)
                        continue;

                    string advertisedIp = root.TryGetProperty("ip", out var ipEl) ? (ipEl.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(advertisedIp) || advertisedIp == "127.0.0.1")
                        advertisedIp = res.RemoteEndPoint.Address.ToString();

                    int port = root.TryGetProperty("port", out var portEl) && portEl.TryGetInt32(out int p) ? p : DefaultHttpPort;
                    string name = root.TryGetProperty("name", out var nameEl) ? (nameEl.GetString() ?? advertisedIp) : advertisedIp;
                    string platform = root.TryGetProperty("platform", out var platEl) ? (platEl.GetString() ?? "android") : "android";
                    bool pinReq = root.TryGetProperty("pinRequired", out var pinEl) && pinEl.ValueKind == JsonValueKind.True;

                    var peer = new PeerDevice
                    {
                        Id = peerId,
                        Name = name,
                        Platform = platform,
                        Ip = advertisedIp,
                        Port = port,
                        PinRequired = pinReq,
                        IsManual = false,
                        LastSeenMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    };
                    _discovered[peerId] = peer;
                    EmitCombinedPeers();
                }
                catch { }
            }
        }
        catch { }
    }

    private async Task BeaconLoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            SendProbe();
            while (!ct.IsCancellationRequested)
            {
                SendBeacon();
                PruneStalePeers();
                await Task.Delay(2500, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void SendBeacon()
    {
        int port = _httpPortProvider();
        if (port <= 0) return;

        var s = _repo.Data.Settings;
        var payloadObj = new
        {
            app = "ProximusBridge",
            v = 1,
            id = s.DeviceId,
            name = s.DeviceName,
            platform = AppRuntime.PlatformName,
            ip = LanUtils.GetBestLanIp(),
            port,
            pinRequired = !string.IsNullOrWhiteSpace(s.PinCode)
        };
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payloadObj));
        BroadcastBytes(bytes);
    }

    private void SendProbe()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("{\"app\":\"ProximusBridge\",\"probe\":true}");
        BroadcastBytes(bytes);
    }

    private static void BroadcastBytes(byte[] bytes)
    {
        try
        {
            using var sender = new UdpClient { EnableBroadcast = true };
            foreach (var bcast in LanUtils.GetBroadcastAddresses())
            {
                try
                {
                    sender.Send(bytes, bytes.Length, new IPEndPoint(bcast, DiscoveryPort));
                }
                catch { }
            }
        }
        catch { }
    }

    private void PruneStalePeers()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool changed = false;
        foreach (var kv in _discovered)
        {
            if (now - kv.Value.LastSeenMs > 12_000)
            {
                if (_discovered.TryRemove(kv.Key, out _)) changed = true;
            }
        }
        if (changed) EmitCombinedPeers();
    }

    private void EmitCombinedPeers()
    {
        var auto = _discovered.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var autoKeys = auto.Select(p => $"{p.Ip}:{p.Port}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var manual = _repo.GetManualPeersSnapshot().Where(p => !autoKeys.Contains($"{p.Ip}:{p.Port}")).ToList();
        PeersChanged?.Invoke(auto.Concat(manual).ToList());
    }
}
