using System.Text.Json;
using Microsoft.Win32;
using ProximusBridge.Models;

namespace ProximusBridge.Core;

public class ConfigRepository
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRunName = "ProximusBridge";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _configPath;
    private readonly object _lock = new();

    public BridgeConfigData Data { get; private set; } = new();

    public ConfigRepository()
    {
        Directory.CreateDirectory(AppRuntime.DataDirectory);
        _configPath = Path.Combine(AppRuntime.DataDirectory, "config.json");
        Load();
    }

    public string DownloadDirectory
    {
        get
        {
            var dir = Data.Settings.DownloadDir;
            if (string.IsNullOrWhiteSpace(dir)) dir = AppRuntime.DefaultDownloadDirectory;
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }
    }

    public void Load()
    {
        lock (_lock)
        {
            if (!File.Exists(_configPath))
            {
                Data = CreateDefault();
                Save();
                return;
            }
            try
            {
                var json = File.ReadAllText(_configPath);
                Data = JsonSerializer.Deserialize<BridgeConfigData>(json, JsonOpts) ?? CreateDefault();
                Data.Settings ??= new BridgeSettings();
                Data.Files ??= new List<BridgeFileItem>();
                Data.Messages ??= new List<BridgeMessage>();
                Data.ManualPeers ??= new List<PeerDevice>();
                if (string.IsNullOrWhiteSpace(Data.Settings.DeviceId))
                    Data.Settings.DeviceId = Guid.NewGuid().ToString();
                if (string.IsNullOrWhiteSpace(Data.Settings.DeviceName))
                    Data.Settings.DeviceName = Environment.MachineName;
                if (string.IsNullOrWhiteSpace(Data.Settings.DownloadDir))
                    Data.Settings.DownloadDir = AppRuntime.DefaultDownloadDirectory;
                if (AppRuntime.IsPortable)
                {
                    Data.Settings.AutoStartWithWindows = false;
                }
            }
            catch
            {
                Data = CreateDefault();
            }
        }
    }

    private static BridgeConfigData CreateDefault()
    {
        var cfg = new BridgeConfigData();
        cfg.Settings.DeviceName = AppRuntime.IsPortable ? $"{Environment.MachineName} (USB)" : Environment.MachineName;
        cfg.Settings.DownloadDir = AppRuntime.DefaultDownloadDirectory;
        if (AppRuntime.IsPortable)
        {
            cfg.Settings.AutoStartWithWindows = false;
            cfg.Settings.MinimizeToTray = false;
        }
        return cfg;
    }

    public void Save()
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(AppRuntime.DataDirectory);
                File.WriteAllText(_configPath, JsonSerializer.Serialize(Data, JsonOpts));
            }
            catch { }
        }
    }

    public List<BridgeFileItem> GetFilesSnapshot()
    {
        lock (_lock)
        {
            return Data.Files.ToList();
        }
    }

    public BridgeFileItem? FindFileById(string id)
    {
        lock (_lock)
        {
            return Data.Files.FirstOrDefault(f => f.Id == id);
        }
    }

    public void AddFile(BridgeFileItem item)
    {
        lock (_lock)
        {
            Data.Files.Insert(0, item);
            if (Data.Files.Count > 200) Data.Files.RemoveRange(200, Data.Files.Count - 200);
            Save();
        }
    }

    public void RemoveFile(string id)
    {
        lock (_lock)
        {
            Data.Files.RemoveAll(f => f.Id == id);
            Save();
        }
    }

    public List<BridgeMessage> GetMessagesSnapshot()
    {
        lock (_lock)
        {
            return Data.Messages.ToList();
        }
    }

    public void AddMessage(BridgeMessage msg)
    {
        lock (_lock)
        {
            Data.Messages.Insert(0, msg);
            if (Data.Messages.Count > 150) Data.Messages.RemoveRange(150, Data.Messages.Count - 150);
            Save();
        }
    }

    public void RemoveMessage(string id)
    {
        lock (_lock)
        {
            Data.Messages.RemoveAll(m => m.Id == id);
            Save();
        }
    }

    public List<PeerDevice> GetManualPeersSnapshot()
    {
        lock (_lock)
        {
            return Data.ManualPeers.ToList();
        }
    }

    public void AddManualPeer(PeerDevice peer)
    {
        lock (_lock)
        {
            Data.ManualPeers.RemoveAll(p => p.Ip == peer.Ip && p.Port == peer.Port);
            peer.IsManual = true;
            Data.ManualPeers.Insert(0, peer);
            Save();
        }
    }

    public static void SetAutostart(bool enabled)
    {
        if (AppRuntime.IsPortable) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key == null) return;
            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exe))
                    key.SetValue(AppRunName, $"\"{exe}\" --autostart", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(AppRunName, throwOnMissingValue: false);
            }
        }
        catch { }
    }
}
