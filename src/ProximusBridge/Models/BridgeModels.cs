using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ProximusBridge.Models;

public class PeerDevice
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("platform")]
    public string Platform { get; set; } = "android";

    [JsonPropertyName("ip")]
    public string Ip { get; set; } = string.Empty;

    [JsonPropertyName("port")]
    public int Port { get; set; } = 47556;

    [JsonPropertyName("pinRequired")]
    public bool PinRequired { get; set; }

    [JsonPropertyName("isManual")]
    public bool IsManual { get; set; }

    [JsonIgnore]
    public long LastSeenMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public string PlatformTag() => Platform.ToLowerInvariant() switch
    {
        "android_tv" => "[TV]",
        "windows" or "windows_portable" => "[ПК]",
        _ => "[Андроид]"
    };

    public string PlatformLabel() => Platform.ToLowerInvariant() switch
    {
        "android_tv" => "Android TV",
        "windows" => "Windows ПК",
        "windows_portable" => "Windows Portable",
        _ => "Android"
    };
}

public class BridgeFileItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("sender")]
    public string Sender { get; set; } = string.Empty;

    [JsonPropertyName("timestampMs")]
    public long TimestampMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [JsonPropertyName("isShared")]
    public bool IsShared { get; set; }

    [JsonPropertyName("localPath")]
    public string LocalPath { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsApk => Name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase);
}

public class RemoteFileItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("sender")]
    public string Sender { get; set; } = string.Empty;

    [JsonPropertyName("timestampMs")]
    public long TimestampMs { get; set; }

    [JsonPropertyName("isShared")]
    public bool IsShared { get; set; }
}

public class BridgeMessage
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString();

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    [JsonPropertyName("sender")]
    public string Sender { get; set; } = string.Empty;

    [JsonPropertyName("timestampMs")]
    public long TimestampMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [JsonPropertyName("isOutgoing")]
    public bool IsOutgoing { get; set; }
}

public class BridgeSettings
{
    [JsonPropertyName("deviceId")]
    public string DeviceId { get; set; } = Guid.NewGuid().ToString();

    [JsonPropertyName("deviceName")]
    public string DeviceName { get; set; } = Environment.MachineName;

    [JsonPropertyName("pinCode")]
    public string PinCode { get; set; } = string.Empty;

    [JsonPropertyName("downloadDir")]
    public string DownloadDir { get; set; } = string.Empty;

    [JsonPropertyName("autoCopyText")]
    public bool AutoCopyText { get; set; } = true;

    [JsonPropertyName("minimizeToTray")]
    public bool MinimizeToTray { get; set; } = true;

    [JsonPropertyName("autoStartWithWindows")]
    public bool AutoStartWithWindows { get; set; } = false;
}

public class BridgeConfigData
{
    [JsonPropertyName("settings")]
    public BridgeSettings Settings { get; set; } = new();

    [JsonPropertyName("files")]
    public List<BridgeFileItem> Files { get; set; } = new();

    [JsonPropertyName("messages")]
    public List<BridgeMessage> Messages { get; set; } = new();

    [JsonPropertyName("manualPeers")]
    public List<PeerDevice> ManualPeers { get; set; } = new();
}

public record TransferProgress(bool Active, string Label = "", int Percent = 0);

public static class FormatUtils
{
    private static readonly Regex UrlRegex = new(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string FormatSize(long bytes)
    {
        if (bytes < 0) return "—";
        if (bytes < 1024) return $"{bytes} Б";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb.ToString("F1", CultureInfo.InvariantCulture)} КБ";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb.ToString("F1", CultureInfo.InvariantCulture)} МБ";
        double gb = mb / 1024.0;
        return $"{gb.ToString("F2", CultureInfo.InvariantCulture)} ГБ";
    }

    public static string FormatTime(long timestampMs)
    {
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(timestampMs).ToLocalTime().ToString("HH:mm");
        }
        catch
        {
            return "";
        }
    }

    public static string? ExtractFirstUrl(string text)
    {
        var m = UrlRegex.Match(text ?? string.Empty);
        return m.Success ? m.Value : null;
    }

    public static string SanitizeFileName(string raw)
    {
        var name = Path.GetFileName((raw ?? string.Empty).Replace('\\', '/')).Trim();
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }
        if (string.IsNullOrWhiteSpace(name)) name = $"file_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        return name.Length > 180 ? name[..180] : name;
    }

    public static string MakeUniqueFilePath(string directory, string fileName)
    {
        Directory.CreateDirectory(directory);
        string safe = SanitizeFileName(fileName);
        string candidate = Path.Combine(directory, safe);
        if (!File.Exists(candidate)) return candidate;

        string stem = Path.GetFileNameWithoutExtension(safe);
        string ext = Path.GetExtension(safe);
        int idx = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(directory, $"{stem} ({idx}){ext}");
            idx++;
        }
        return candidate;
    }
}
