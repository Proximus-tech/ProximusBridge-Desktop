using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ProximusBridge.Models;

namespace ProximusBridge.Core;

public static class BridgeClient
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseProxy = false, // Always connect directly on LAN even if ProximusGate system proxy is active!
        ConnectTimeout = TimeSpan.FromSeconds(6)
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static async Task<PeerDevice?> ProbeDeviceAsync(string ip, int port)
    {
        try
        {
            using var cts = new CancellationTokenSource(4000);
            using var resp = await Http.GetAsync($"http://{ip}:{port}/api/info", cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            return new PeerDevice
            {
                Id = r.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? $"{ip}:{port}") : $"{ip}:{port}",
                Name = r.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? ip) : ip,
                Platform = r.TryGetProperty("platform", out var pEl) ? (pEl.GetString() ?? "android") : "android",
                Ip = ip,
                Port = port,
                PinRequired = r.TryGetProperty("pinRequired", out var pinEl) && pinEl.ValueKind == JsonValueKind.True,
                IsManual = true
            };
        }
        catch
        {
            return null;
        }
    }

    public static async Task<(bool Ok, string Error)> SendTextAsync(PeerDevice peer, string text, string senderName, string pin)
    {
        try
        {
            using var cts = new CancellationTokenSource(10000);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://{peer.Ip}:{peer.Port}/api/message");
            if (!string.IsNullOrWhiteSpace(pin)) req.Headers.TryAddWithoutValidation("X-Pin", pin);
            string payload = JsonSerializer.Serialize(new { text, sender = senderName });
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");

            using var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode) return (true, string.Empty);
            if (resp.StatusCode == HttpStatusCode.Forbidden) return (false, "Неверный PIN-код");
            return (false, $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static async Task<(bool Ok, string Error)> SendFileAsync(
        PeerDevice peer,
        string filePath,
        string senderName,
        string pin,
        Action<TransferProgress> onProgress)
    {
        if (!File.Exists(filePath)) return (false, "Файл не найден");
        var fi = new FileInfo(filePath);
        string fileName = fi.Name;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://{peer.Ip}:{peer.Port}/api/upload");
            req.Headers.TryAddWithoutValidation("X-File-Name", Uri.EscapeDataString(fileName));
            req.Headers.TryAddWithoutValidation("X-Sender-Name", Uri.EscapeDataString(senderName));
            if (!string.IsNullOrWhiteSpace(pin)) req.Headers.TryAddWithoutValidation("X-Pin", pin);

            req.Content = new StreamingFileContent(filePath, fi.Length, fileName, onProgress);

            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode) return (true, string.Empty);
            if (resp.StatusCode == HttpStatusCode.Forbidden) return (false, "Неверный PIN-код");
            return (false, $"HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
        finally
        {
            onProgress(new TransferProgress(false));
        }
    }

    public static async Task<(bool Ok, List<RemoteFileItem> Files, string Error)> FetchRemoteFilesAsync(PeerDevice peer, string pin)
    {
        try
        {
            using var cts = new CancellationTokenSource(8000);
            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://{peer.Ip}:{peer.Port}/api/files");
            if (!string.IsNullOrWhiteSpace(pin)) req.Headers.TryAddWithoutValidation("X-Pin", pin);

            using var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.Forbidden)
                return (false, new List<RemoteFileItem>(), "Неверный PIN-код");
            if (!resp.IsSuccessStatusCode)
                return (false, new List<RemoteFileItem>(), $"HTTP {(int)resp.StatusCode}");

            string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            var list = JsonSerializer.Deserialize<List<RemoteFileItem>>(body, JsonOpts) ?? new List<RemoteFileItem>();
            return (true, list, string.Empty);
        }
        catch (Exception ex)
        {
            return (false, new List<RemoteFileItem>(), ex.Message);
        }
    }

    public static async Task<(bool Ok, BridgeFileItem? Saved, string Error)> DownloadRemoteFileAsync(
        PeerDevice peer,
        RemoteFileItem remote,
        string destDirectory,
        string pin,
        Action<TransferProgress> onProgress)
    {
        string destPath = FormatUtils.MakeUniqueFilePath(destDirectory, remote.Name);
        string finalName = Path.GetFileName(destPath);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://{peer.Ip}:{peer.Port}/api/download/{Uri.EscapeDataString(remote.Id)}");
            if (!string.IsNullOrWhiteSpace(pin)) req.Headers.TryAddWithoutValidation("X-Pin", pin);

            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.Forbidden)
                return (false, null, "Неверный PIN-код");
            if (!resp.IsSuccessStatusCode)
                return (false, null, $"HTTP {(int)resp.StatusCode}");

            long totalLen = resp.Content.Headers.ContentLength ?? remote.Size;
            long downloaded = 0;
            var sw = Stopwatch.StartNew();
            long lastUiMs = 0;

            onProgress(new TransferProgress(true, $"Скачивание {finalName}…", 0));

            await using var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            await using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                byte[] buf = new byte[65536];
                while (true)
                {
                    int n = await src.ReadAsync(buf).ConfigureAwait(false);
                    if (n <= 0) break;
                    await fs.WriteAsync(buf.AsMemory(0, n)).ConfigureAwait(false);
                    downloaded += n;

                    long nowMs = sw.ElapsedMilliseconds;
                    if (nowMs - lastUiMs >= 150)
                    {
                        lastUiMs = nowMs;
                        double sec = Math.Max(0.001, nowMs / 1000.0);
                        double mbps = (downloaded / (1024.0 * 1024.0)) / sec;
                        int pct = totalLen > 0 ? (int)Math.Clamp((downloaded * 100L) / totalLen, 0, 100) : 0;
                        onProgress(new TransferProgress(
                            true,
                            $"Скачивание {finalName} • {pct}% ({mbps.ToString("F1", CultureInfo.InvariantCulture)} МБ/с)",
                            pct
                        ));
                    }
                }
                await fs.FlushAsync().ConfigureAwait(false);
            }

            var item = new BridgeFileItem
            {
                Name = finalName,
                Size = downloaded,
                Sender = peer.Name,
                IsShared = false,
                LocalPath = destPath
            };
            return (true, item, string.Empty);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
            return (false, null, ex.Message);
        }
        finally
        {
            onProgress(new TransferProgress(false));
        }
    }

    private sealed class StreamingFileContent : HttpContent
    {
        private readonly string _path;
        private readonly long _length;
        private readonly string _fileName;
        private readonly Action<TransferProgress> _onProgress;

        public StreamingFileContent(string path, long length, string fileName, Action<TransferProgress> onProgress)
        {
            _path = path;
            _length = length;
            _fileName = fileName;
            _onProgress = onProgress;
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            Headers.ContentLength = length;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var sw = Stopwatch.StartNew();
            long sent = 0;
            long lastUiMs = 0;
            _onProgress(new TransferProgress(true, $"Отправка {_fileName}…", 0));

            await using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
            byte[] buf = new byte[65536];
            while (true)
            {
                int n = await fs.ReadAsync(buf).ConfigureAwait(false);
                if (n <= 0) break;
                await stream.WriteAsync(buf.AsMemory(0, n)).ConfigureAwait(false);
                sent += n;

                long nowMs = sw.ElapsedMilliseconds;
                if (nowMs - lastUiMs >= 150)
                {
                    lastUiMs = nowMs;
                    double sec = Math.Max(0.001, nowMs / 1000.0);
                    double mbps = (sent / (1024.0 * 1024.0)) / sec;
                    int pct = _length > 0 ? (int)Math.Clamp((sent * 100L) / _length, 0, 100) : 0;
                    _onProgress(new TransferProgress(
                        true,
                        $"Отправка {_fileName} • {pct}% ({mbps.ToString("F1", CultureInfo.InvariantCulture)} МБ/с)",
                        pct
                    ));
                }
            }
            await stream.FlushAsync().ConfigureAwait(false);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }
    }
}
