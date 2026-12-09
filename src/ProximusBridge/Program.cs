using System.Windows.Forms;
using ProximusBridge.Core;
using ProximusBridge.UI;

namespace ProximusBridge;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(true, "ProximusBridge_Desktop_SingleInstance_v1", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "ProximusBridge уже запущен (проверьте значок в системном трее возле часов).",
                "ProximusBridge",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information
            );
            return;
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

        bool isAutoStart = args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));
        var initialFiles = args.Where(a => !a.StartsWith("--") && File.Exists(a)).ToList();

        var repo = new ConfigRepository();
        Application.Run(new MainForm(repo, isAutoStart, initialFiles));
    }
}
