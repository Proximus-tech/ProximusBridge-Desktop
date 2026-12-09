using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ProximusBridge.Core;

public record AdapterIpOption(string Ip, string Label, int Score)
{
    public override string ToString() => $"{Ip}  ({Label})";
}

public static class LanUtils
{
    private static readonly string[] VirtualKeywords =
    {
        "virtual", "vmware", "vbox", "virtualbox", "hyper-v", "vethernet",
        "wsl", "docker", "tailscale", "zerotier", "wintun", "wireguard", "tap-", "hamachi", "radmin"
    };

    public static List<AdapterIpOption> GetAllLanIps()
    {
        var list = new List<AdapterIpOption>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                string desc = $"{ni.Name} {ni.Description}".ToLowerInvariant();
                bool isVirtual = VirtualKeywords.Any(k => desc.Contains(k));

                var ipProps = ni.GetIPProperties();
                bool hasGateway = ipProps.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork);

                foreach (var ua in ipProps.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.ToString();
                    if (ip.StartsWith("127.") || ip.StartsWith("169.254.") || ip.StartsWith("10.233.233.")) continue;

                    int score = 0;
                    if (!isVirtual) score += 50;
                    if (hasGateway) score += 40;
                    if (ni.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet) score += 30;
                    if (ip.StartsWith("192.168.")) score += 20;
                    else if (ip.StartsWith("10.")) score += 10;

                    list.Add(new AdapterIpOption(ip, ni.Name, score));
                }
            }
        }
        catch { }

        var sorted = list
            .GroupBy(x => x.Ip)
            .Select(g => g.OrderByDescending(x => x.Score).First())
            .OrderByDescending(x => x.Score)
            .ToList();

        if (sorted.Count == 0)
            sorted.Add(new AdapterIpOption("127.0.0.1", "Loopback", 0));

        return sorted;
    }

    public static string GetBestLanIp() => GetAllLanIps()[0].Ip;

    public static List<IPAddress> GetBroadcastAddresses()
    {
        var set = new HashSet<IPAddress>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                    byte[] ip = ua.Address.GetAddressBytes();
                    byte[] mask = ua.IPv4Mask.GetAddressBytes();
                    if (ip[0] == 127 || (ip[0] == 169 && ip[1] == 254)) continue;
                    byte[] bcast = new byte[4];
                    for (int i = 0; i < 4; i++) bcast[i] = (byte)(ip[i] | ~mask[i]);
                    set.Add(new IPAddress(bcast));
                }
            }
        }
        catch { }
        set.Add(IPAddress.Broadcast);
        return set.ToList();
    }
}
