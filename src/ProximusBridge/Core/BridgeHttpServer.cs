using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ProximusBridge.Models;

namespace ProximusBridge.Core;

public sealed class BridgeHttpServer : IDisposable
{
    private readonly ConfigRepository _repo;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public int BoundPort { get; private set; }

    public event Action<BridgeFileItem>? FileReceived;
    public event Action<BridgeMessage>? MessageReceived;
    public event Action<TransferProgress>? ProgressChanged;

    public BridgeHttpServer(ConfigRepository repo)
    {
        _repo = repo;
    }

    public int Start(int preferredPort = DiscoveryManager.DefaultHttpPort)
    {
        Stop();
        TcpListener? bound = null;
        for (int p = preferredPort; p <= preferredPort + 15; p++)
        {
            try
            {
                var l = new TcpListener(IPAddress.Any, p);
                l.Start(64);
                bound = l;
                BoundPort = p;
                break;
            }
            catch { }
        }
        if (bound == null)
        {
            var l = new TcpListener(IPAddress.Any, 0);
            l.Start(64);
            bound = l;
            BoundPort = ((IPEndPoint)l.LocalEndpoint).Port;
        }

        _listener = bound;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => AcceptLoopAsync(bound, ct), ct);
        return BoundPort;
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        BoundPort = 0;
    }

    public void Dispose() => Stop();

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }
            client.NoDelay = true;
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var hdrCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                hdrCts.CancelAfter(20000);

                byte[]? headerBytes = await ReadHttpHeadersAsync(stream, 32768, hdrCts.Token).ConfigureAwait(false);
                if (headerBytes == null || headerBytes.Length == 0) return;

                string headerText = Encoding.Latin1.GetString(headerBytes);
                string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length == 0) return;

                string[] reqParts = lines[0].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (reqParts.Length < 2) return;

                string method = reqParts[0].ToUpperInvariant();
                string fullTarget = reqParts[1];
                int qIdx = fullTarget.IndexOf('?');
                string path = qIdx >= 0 ? fullTarget[..qIdx] : fullTarget;
                var query = ParseQuery(qIdx >= 0 ? fullTarget[(qIdx + 1)..] : string.Empty);

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Length; i++)
                {
                    int c = lines[i].IndexOf(':');
                    if (c > 0)
                        headers[lines[i][..c].Trim()] = lines[i][(c + 1)..].Trim();
                }

                if (method == "OPTIONS")
                {
                    await SendSimpleAsync(stream, "204 No Content", "text/plain", Array.Empty<byte>(), ct).ConfigureAwait(false);
                    return;
                }

                if (headers.TryGetValue("Expect", out var expectVal) &&
                    expectVal.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    await stream.WriteAsync(cont, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                }

                if (method == "GET" && (path == "/" || path == "/index.html"))
                {
                    byte[] htmlBytes = Encoding.UTF8.GetBytes(BuildWebUiHtml());
                    await SendSimpleAsync(stream, "200 OK", "text/html; charset=utf-8", htmlBytes, ct).ConfigureAwait(false);
                    return;
                }

                if (method == "GET" && path == "/api/info")
                {
                    var s = _repo.Data.Settings;
                    var json = JsonSerializer.Serialize(new
                    {
                        app = "ProximusBridge",
                        v = 1,
                        id = s.DeviceId,
                        name = s.DeviceName,
                        platform = AppRuntime.PlatformName,
                        port = BoundPort,
                        pinRequired = !string.IsNullOrWhiteSpace(s.PinCode)
                    });
                    await SendJsonAsync(stream, "200 OK", json, ct).ConfigureAwait(false);
                    return;
                }

                // PIN check
                string reqPin = _repo.Data.Settings.PinCode?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(reqPin))
                {
                    headers.TryGetValue("X-Pin", out var hdrPin);
                    query.TryGetValue("pin", out var qryPin);
                    string provided = !string.IsNullOrEmpty(hdrPin) ? hdrPin : (qryPin ?? string.Empty);
                    if (provided != reqPin)
                    {
                        await SendJsonAsync(stream, "403 Forbidden", "{\"ok\":false,\"error\":\"Требуется верный PIN-код\"}", ct).ConfigureAwait(false);
                        return;
                    }
                }

                if (method == "GET" && path == "/api/files")
                {
                    var files = _repo.GetFilesSnapshot()
                        .Where(f => !string.IsNullOrWhiteSpace(f.LocalPath) && File.Exists(f.LocalPath))
                        .Select(f => new
                        {
                            id = f.Id,
                            name = f.Name,
                            size = new FileInfo(f.LocalPath).Length,
                            sender = f.Sender,
                            timestampMs = f.TimestampMs,
                            isShared = f.IsShared,
                            isApk = f.IsApk
                        })
                        .ToList();
                    await SendJsonAsync(stream, "200 OK", JsonSerializer.Serialize(files), ct).ConfigureAwait(false);
                }
                else if (method == "GET" && path == "/api/messages")
                {
                    var msgs = _repo.GetMessagesSnapshot();
                    await SendJsonAsync(stream, "200 OK", JsonSerializer.Serialize(msgs), ct).ConfigureAwait(false);
                }
                else if (method == "POST" && path == "/api/message")
                {
                    int len = headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out int parsed)
                        ? Math.Clamp(parsed, 0, 1_048_576)
                        : 0;
                    byte[] body = await ReadExactAsync(stream, len, ct).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(body));
                    string text = doc.RootElement.TryGetProperty("text", out var tEl) ? (tEl.GetString() ?? "").Trim() : "";
                    string sender = doc.RootElement.TryGetProperty("sender", out var sEl) ? (sEl.GetString() ?? "").Trim() : "Браузер";
                    if (string.IsNullOrWhiteSpace(sender)) sender = "Браузер";

                    if (string.IsNullOrEmpty(text))
                    {
                        await SendJsonAsync(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"Пустой текст\"}", ct).ConfigureAwait(false);
                    }
                    else
                    {
                        var msg = new BridgeMessage { Text = text, Sender = sender, IsOutgoing = false };
                        _repo.AddMessage(msg);
                        MessageReceived?.Invoke(msg);
                        await SendJsonAsync(stream, "200 OK", JsonSerializer.Serialize(new { ok = true, id = msg.Id }), ct).ConfigureAwait(false);
                    }
                }
                else if (method == "POST" && path == "/api/upload")
                {
                    await HandleUploadAsync(stream, headers, ct).ConfigureAwait(false);
                }
                else if (method == "GET" && path.StartsWith("/api/download/", StringComparison.Ordinal))
                {
                    string fileId = Uri.UnescapeDataString(path["/api/download/".Length..].Trim());
                    await HandleDownloadAsync(stream, fileId, ct).ConfigureAwait(false);
                }
                else
                {
                    await SendJsonAsync(stream, "404 Not Found", "{\"ok\":false,\"error\":\"Not found\"}", ct).ConfigureAwait(false);
                }
            }
            catch { }
        }
    }

    private async Task HandleUploadAsync(NetworkStream stream, Dictionary<string, string> headers, CancellationToken ct)
    {
        long contentLength = headers.TryGetValue("Content-Length", out var cl) && long.TryParse(cl, out long parsedLen)
            ? parsedLen
            : -1L;

        string rawName = headers.TryGetValue("X-File-Name", out var fn) ? SafeDecode(fn) : $"file_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        string sender = headers.TryGetValue("X-Sender-Name", out var sn) ? SafeDecode(sn) : "Браузер";
        if (string.IsNullOrWhiteSpace(sender)) sender = "Браузер";

        string destPath = FormatUtils.MakeUniqueFilePath(_repo.DownloadDirectory, rawName);
        string finalName = Path.GetFileName(destPath);
        long totalRead = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long lastUiMs = 0;

        ProgressChanged?.Invoke(new TransferProgress(true, $"Приём: {finalName}…", 0));

        try
        {
            await using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                byte[] buf = new byte[65536];
                while (!ct.IsCancellationRequested)
                {
                    int toRead = contentLength >= 0
                        ? (int)Math.Min(buf.Length, contentLength - totalRead)
                        : buf.Length;
                    if (toRead <= 0) break;

                    int n = await stream.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
                    if (n <= 0) break;

                    await fs.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    totalRead += n;

                    long nowMs = sw.ElapsedMilliseconds;
                    if (nowMs - lastUiMs >= 150)
                    {
                        lastUiMs = nowMs;
                        double sec = Math.Max(0.001, nowMs / 1000.0);
                        double mbps = (totalRead / (1024.0 * 1024.0)) / sec;
                        int pct = contentLength > 0 ? (int)Math.Clamp((totalRead * 100L) / contentLength, 0, 100) : 0;
                        ProgressChanged?.Invoke(new TransferProgress(
                            true,
                            $"Приём {finalName} • {pct}% ({mbps.ToString("F1", CultureInfo.InvariantCulture)} МБ/с)",
                            pct
                        ));
                    }
                }
                await fs.FlushAsync(ct).ConfigureAwait(false);
            }

            var item = new BridgeFileItem
            {
                Name = finalName,
                Size = totalRead,
                Sender = sender,
                IsShared = false,
                LocalPath = destPath
            };
            _repo.AddFile(item);
            FileReceived?.Invoke(item);

            await SendJsonAsync(stream, "200 OK", JsonSerializer.Serialize(new
            {
                ok = true,
                id = item.Id,
                name = item.Name,
                size = item.Size
            }), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
            await SendJsonAsync(stream, "500 Internal Server Error", JsonSerializer.Serialize(new { ok = false, error = ex.Message }), ct).ConfigureAwait(false);
        }
        finally
        {
            ProgressChanged?.Invoke(new TransferProgress(false));
        }
    }

    private async Task HandleDownloadAsync(NetworkStream stream, string fileId, CancellationToken ct)
    {
        var item = _repo.FindFileById(fileId);
        if (item == null || string.IsNullOrWhiteSpace(item.LocalPath) || !File.Exists(item.LocalPath))
        {
            await SendJsonAsync(stream, "404 Not Found", "{\"ok\":false,\"error\":\"Файл не найден\"}", ct).ConfigureAwait(false);
            return;
        }

        var fi = new FileInfo(item.LocalPath);
        string encName = Uri.EscapeDataString(item.Name);
        string hdr =
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: application/octet-stream\r\n" +
            $"Content-Length: {fi.Length}\r\n" +
            $"Content-Disposition: attachment; filename*=UTF-8''{encName}\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Connection: close\r\n\r\n";

        byte[] hdrBytes = Encoding.Latin1.GetBytes(hdr);
        await stream.WriteAsync(hdrBytes, ct).ConfigureAwait(false);

        await using var fs = new FileStream(item.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        byte[] buf = new byte[65536];
        while (!ct.IsCancellationRequested)
        {
            int n = await fs.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n <= 0) break;
            await stream.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
        }
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task SendJsonAsync(Stream s, string status, string json, CancellationToken ct) =>
        await SendSimpleAsync(s, status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);

    private static async Task SendSimpleAsync(Stream s, string status, string contentType, byte[] body, CancellationToken ct)
    {
        string hdr =
            $"HTTP/1.1 {status}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Access-Control-Allow-Headers: *\r\n" +
            "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
            "Connection: close\r\n\r\n";
        byte[] hdrBytes = Encoding.Latin1.GetBytes(hdr);
        await s.WriteAsync(hdrBytes, ct).ConfigureAwait(false);
        if (body.Length > 0) await s.WriteAsync(body, ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadHttpHeadersAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream(512);
        byte[] one = new byte[1];
        int state = 0;
        while (ms.Length < maxBytes)
        {
            int n = await stream.ReadAsync(one.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (n == 0) return ms.Length == 0 ? null : ms.ToArray();
            byte b = one[0];
            ms.WriteByte(b);
            state = state switch
            {
                0 => b == 13 ? 1 : 0,
                1 => b == 10 ? 2 : (b == 13 ? 1 : 0),
                2 => b == 13 ? 3 : 0,
                3 => b == 10 ? 4 : 0,
                _ => 0
            };
            if (state == 4) return ms.ToArray();
        }
        return ms.ToArray();
    }

    private static async Task<byte[]> ReadExactAsync(Stream stream, int count, CancellationToken ct)
    {
        byte[] buf = new byte[count];
        int off = 0;
        while (off < count)
        {
            int n = await stream.ReadAsync(buf.AsMemory(off, count - off), ct).ConfigureAwait(false);
            if (n <= 0) break;
            off += n;
        }
        return off == count ? buf : buf[..off];
    }

    private static Dictionary<string, string> ParseQuery(string q)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(q)) return map;
        foreach (var part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq > 0) map[SafeDecode(part[..eq])] = SafeDecode(part[(eq + 1)..]);
        }
        return map;
    }

    private static string SafeDecode(string s)
    {
        try { return Uri.UnescapeDataString(s.Replace("+", " ")); }
        catch { return s; }
    }

    private string BuildWebUiHtml()
    {
        var s = _repo.Data.Settings;
        string devEsc = WebUtility.HtmlEncode(s.DeviceName);
        string pinBlock = !string.IsNullOrWhiteSpace(s.PinCode)
            ? "<div class=\"card\"><label>PIN-код доступа</label><input id=\"pin\" type=\"password\" placeholder=\"Введите PIN\" oninput=\"savePin()\"></div>"
            : "<input id=\"pin\" type=\"hidden\" value=\"\">";

        return $$"""
<!DOCTYPE html>
<html lang="ru">
<head>
<meta charset="UTF-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>ProximusBridge — {{devEsc}}</title>
<style>
  *{box-sizing:border-box}
  body{font-family:-apple-system,BlinkMacSystemFont,Roboto,Segoe UI,sans-serif;background:#0B1120;color:#F8FAFC;margin:0;padding:16px}
  .wrap{max-width:600px;margin:0 auto}
  h1{font-size:22px;margin:0 0 2px;color:#38BDF8}
  .sub{color:#94A3B8;font-size:13px;margin:0 0 14px}
  .card{background:#151F32;border:1px solid #2C3B55;border-radius:14px;padding:15px;margin-bottom:14px}
  h2{font-size:15px;margin:0 0 10px;color:#F8FAFC}
  label{display:block;font-size:12px;color:#94A3B8;margin-bottom:6px}
  input,textarea{width:100%;background:#0F172A;border:1px solid #2C3B55;border-radius:9px;color:#F8FAFC;padding:10px;font-size:14px}
  textarea{min-height:70px;resize:vertical}
  .drop{border:2px dashed #38BDF8;border-radius:12px;padding:18px;text-align:center;color:#94A3B8;margin-bottom:10px;cursor:pointer}
  button{width:100%;background:#10B981;color:#fff;border:none;border-radius:10px;padding:11px;font-size:14px;font-weight:700;margin-top:8px;cursor:pointer}
  button.sec{background:#1E293B;border:1px solid #38BDF8;color:#38BDF8}
  .bar-bg{height:10px;background:#0F172A;border-radius:6px;overflow:hidden;margin-top:10px;display:none}
  .bar{height:100%;width:0%;background:#10B981;transition:width .1s}
  .msg{margin-top:8px;font-size:13px;font-weight:600}
  .ok{color:#10B981}.err{color:#EF4444}
  .item{display:flex;align-items:center;justify-content:space-between;gap:10px;padding:10px 0;border-bottom:1px solid #2C3B55}
  .item:last-child{border-bottom:none}
  .iname{font-weight:600;font-size:14px;word-break:break-all}
  .imeta{font-size:12px;color:#94A3B8;margin-top:2px}
  .dl{background:#1E3A5F;color:#38BDF8;text-decoration:none;padding:7px 12px;border-radius:8px;font-size:13px;font-weight:700;white-space:nowrap}
  .copybtn{width:auto;margin:0;padding:7px 12px;font-size:12px}
</style>
</head>
<body>
<div class="wrap">
  <h1>ProximusBridge</h1>
  <p class="sub">Подключено к ПК: <b>{{devEsc}}</b> • Локальный обмен в обе стороны</p>
  {{pinBlock}}

  <div class="card">
    <h2>Отправить файлы на {{devEsc}}</h2>
    <div class="drop" onclick="document.getElementById('fileIn').click()">
      Нажмите, чтобы выбрать файлы (можно несколько сразу, любого размера)
    </div>
    <input id="fileIn" type="file" multiple style="display:none" onchange="uploadFiles(this.files)">
    <div id="barBg" class="bar-bg"><div id="bar" class="bar"></div></div>
    <div id="upMsg" class="msg"></div>
  </div>

  <div class="card">
    <h2>Отправить текст или ссылку</h2>
    <textarea id="txtIn" placeholder="Вставьте ссылку, логин, пароль или заметку…"></textarea>
    <button class="sec" onclick="sendText()">Отправить текст на компьютер</button>
    <div id="txtMsg" class="msg"></div>
  </div>

  <div class="card">
    <h2>Файлы на {{devEsc}} (скачать к себе)</h2>
    <div id="filesList" style="color:#94A3B8;font-size:13px">Загрузка…</div>
  </div>

  <div class="card">
    <h2>Обмен текстом и ссылками</h2>
    <div id="msgsList" style="color:#94A3B8;font-size:13px">Загрузка…</div>
  </div>
</div>
<script>
const pinEl = document.getElementById('pin');
if (pinEl && pinEl.type !== 'hidden') { pinEl.value = localStorage.getItem('pb_pin') || ''; }
function getPin(){ return pinEl ? pinEl.value.trim() : ''; }
function savePin(){ localStorage.setItem('pb_pin', getPin()); loadAll(); }
function fmtSize(b){
  if(b<1024) return b+' Б';
  if(b<1048576) return (b/1024).toFixed(1)+' КБ';
  if(b<1073741824) return (b/1048576).toFixed(1)+' МБ';
  return (b/1073741824).toFixed(2)+' ГБ';
}
function esc(s){ return String(s).replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;'); }

async function uploadFiles(fileList){
  const files = Array.from(fileList || []);
  if(!files.length) return;
  const barBg = document.getElementById('barBg');
  const bar = document.getElementById('bar');
  const msg = document.getElementById('upMsg');
  barBg.style.display = 'block';
  for(let i=0;i<files.length;i++){
    const f = files[i];
    msg.className='msg';
    msg.textContent='Отправка ('+(i+1)+'/'+files.length+'): '+f.name+'…';
    try{
      await new Promise((resolve,reject)=>{
        const xhr = new XMLHttpRequest();
        xhr.open('POST','/api/upload',true);
        xhr.setRequestHeader('X-File-Name', encodeURIComponent(f.name));
        xhr.setRequestHeader('X-Sender-Name', encodeURIComponent('Браузер'));
        if(getPin()) xhr.setRequestHeader('X-Pin', getPin());
        xhr.upload.onprogress = e => {
          if(e.lengthComputable){
            const pct = Math.round(e.loaded*100/e.total);
            bar.style.width = pct+'%';
            msg.textContent = 'Отправка '+f.name+' — '+pct+'%';
          }
        };
        xhr.onload = () => {
          if(xhr.status>=200 && xhr.status<300) resolve();
          else reject(new Error('HTTP '+xhr.status));
        };
        xhr.onerror = () => reject(new Error('Ошибка сети'));
        xhr.send(f);
      });
    }catch(e){
      msg.className='msg err';
      msg.textContent='Ошибка: '+e.message;
      return;
    }
  }
  bar.style.width='100%';
  msg.className='msg ok';
  msg.textContent='Готово! Отправлено файлов: '+files.length;
  document.getElementById('fileIn').value='';
  loadAll();
}

async function sendText(){
  const txt = document.getElementById('txtIn').value.trim();
  const msg = document.getElementById('txtMsg');
  if(!txt){ msg.className='msg err'; msg.textContent='Введите текст'; return; }
  try{
    const r = await fetch('/api/message', {
      method:'POST',
      headers:{'Content-Type':'application/json','X-Pin':getPin()},
      body: JSON.stringify({text:txt, sender:'Браузер'})
    });
    const j = await r.json();
    if(j.ok){
      msg.className='msg ok';
      msg.textContent='Текст отправлен!';
      document.getElementById('txtIn').value='';
      loadAll();
    }else{
      msg.className='msg err';
      msg.textContent=j.error||'Ошибка';
    }
  }catch(e){
    msg.className='msg err';
    msg.textContent='Ошибка отправки';
  }
}

function copyText(t){
  navigator.clipboard?.writeText(t).then(()=>alert('Скопировано!')).catch(()=>prompt('Скопируйте текст:', t));
}

async function loadAll(){
  const headers = {'X-Pin': getPin()};
  try{
    const rf = await fetch('/api/files', {headers});
    if(rf.status===403){
      document.getElementById('filesList').innerHTML='<span class="err">Введите верный PIN-код выше</span>';
      document.getElementById('msgsList').innerHTML='<span class="err">Введите верный PIN-код выше</span>';
      return;
    }
    const files = await rf.json();
    const fl = document.getElementById('filesList');
    if(!files.length){ fl.textContent='Пока нет файлов для скачивания.'; }
    else {
      const pq = getPin() ? '?pin='+encodeURIComponent(getPin()) : '';
      fl.innerHTML = files.map(f=>
        '<div class="item"><div><div class="iname">'+esc(f.name)+'</div><div class="imeta">'+fmtSize(f.size)+' • '+esc(f.sender)+'</div></div>'+
        '<a class="dl" href="/api/download/'+encodeURIComponent(f.id)+pq+'">Скачать</a></div>'
      ).join('');
    }
    const rm = await fetch('/api/messages', {headers});
    const msgs = await rm.json();
    const ml = document.getElementById('msgsList');
    if(!msgs.length){ ml.textContent='Пока нет текстовых сообщений.'; }
    else {
      ml.innerHTML = msgs.map((m,idx)=>
        '<div class="item"><div><div class="iname">'+esc(m.text)+'</div><div class="imeta">от '+esc(m.sender)+'</div></div>'+
        '<button class="sec copybtn" onclick="copyText(window._msgs['+idx+'])">Копировать</button></div>'
      ).join('');
      window._msgs = msgs.map(m=>m.text);
    }
  }catch(e){}
}
loadAll();
setInterval(loadAll, 5000);
</script>
</body>
</html>
""";
    }
}
