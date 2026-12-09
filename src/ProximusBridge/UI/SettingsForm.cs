using System.Drawing;
using System.Windows.Forms;
using ProximusBridge.Core;
using ProximusBridge.Models;

namespace ProximusBridge.UI;

public class SettingsForm : Form
{
    private readonly TextBox _tbDeviceName;
    private readonly TextBox _tbPin;
    private readonly TextBox _tbDownloadDir;
    private readonly CheckBox _cbAutoCopy;
    private readonly CheckBox _cbMinTray;
    private readonly CheckBox _cbAutoStart;

    public string DeviceName => _tbDeviceName.Text.Trim();
    public string PinCode => _tbPin.Text.Trim();
    public string DownloadDir => _tbDownloadDir.Text.Trim();
    public bool AutoCopyText => _cbAutoCopy.Checked;
    public bool MinimizeToTray => _cbMinTray.Checked;
    public bool AutoStartWithWindows => !AppRuntime.IsPortable && _cbAutoStart.Checked;

    public SettingsForm(BridgeSettings s)
    {
        Text = AppRuntime.IsPortable ? "Настройки ProximusBridge Portable" : "Настройки ProximusBridge";
        Icon = Theme.LoadAppIcon();
        BackColor = Theme.BgPrimary;
        ForeColor = Theme.TextPrimary;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(510, 415);

        int y = 16;

        Controls.Add(new Label
        {
            Text = "Имя компьютера в локальной сети",
            ForeColor = Theme.TextSecondary,
            Font = new Font("Segoe UI", 9.5f),
            AutoSize = true,
            Location = new Point(18, y)
        });
        y += 22;

        _tbDeviceName = Theme.CreateTextBox("Мой ПК");
        _tbDeviceName.Bounds = new Rectangle(18, y, 474, 28);
        _tbDeviceName.Text = s.DeviceName;
        Controls.Add(_tbDeviceName);
        y += 40;

        Controls.Add(new Label
        {
            Text = "PIN-код защиты (оставьте пустым для открытого домашнего доступа)",
            ForeColor = Theme.TextSecondary,
            Font = new Font("Segoe UI", 9.5f),
            AutoSize = true,
            Location = new Point(18, y)
        });
        y += 22;

        _tbPin = Theme.CreateTextBox("Например: 1234 (необязательно)");
        _tbPin.MaxLength = 8;
        _tbPin.Bounds = new Rectangle(18, y, 220, 28);
        _tbPin.Text = s.PinCode;
        Controls.Add(_tbPin);
        y += 40;

        Controls.Add(new Label
        {
            Text = "Папка для сохранения входящих файлов",
            ForeColor = Theme.TextSecondary,
            Font = new Font("Segoe UI", 9.5f),
            AutoSize = true,
            Location = new Point(18, y)
        });
        y += 22;

        _tbDownloadDir = Theme.CreateTextBox();
        _tbDownloadDir.Bounds = new Rectangle(18, y, 368, 28);
        _tbDownloadDir.Text = string.IsNullOrWhiteSpace(s.DownloadDir) ? AppRuntime.DefaultDownloadDirectory : s.DownloadDir;
        Controls.Add(_tbDownloadDir);

        var btnBrowse = Theme.CreateButton("Выбрать…", Theme.BgElevated, Theme.AccentCyan, 98, 28);
        btnBrowse.Location = new Point(394, y);
        btnBrowse.Click += (_, _) =>
        {
            using var fbd = new FolderBrowserDialog { SelectedPath = _tbDownloadDir.Text };
            if (fbd.ShowDialog(this) == DialogResult.OK)
                _tbDownloadDir.Text = fbd.SelectedPath;
        };
        Controls.Add(btnBrowse);
        y += 44;

        _cbAutoCopy = new CheckBox
        {
            Text = "Автоматически копировать входящий текст в буфер обмена (Ctrl+V)",
            Checked = s.AutoCopyText,
            ForeColor = Theme.TextPrimary,
            AutoSize = true,
            Location = new Point(18, y)
        };
        Controls.Add(_cbAutoCopy);
        y += 30;

        _cbMinTray = new CheckBox
        {
            Text = AppRuntime.IsPortable
                ? "Сворачивать в трей при закрытии (выключите для выхода по крестику)"
                : "Сворачивать в системный трей при закрытии окна",
            Checked = s.MinimizeToTray,
            ForeColor = Theme.TextPrimary,
            AutoSize = true,
            Location = new Point(18, y)
        };
        Controls.Add(_cbMinTray);
        y += 30;

        _cbAutoStart = new CheckBox
        {
            Text = AppRuntime.IsPortable
                ? "Автозапуск с Windows (отключён в Portable-режиме для флешки)"
                : "Запускать ProximusBridge автоматически при входе в Windows",
            Checked = !AppRuntime.IsPortable && s.AutoStartWithWindows,
            Enabled = !AppRuntime.IsPortable,
            ForeColor = AppRuntime.IsPortable ? Theme.TextMuted : Theme.TextPrimary,
            AutoSize = true,
            Location = new Point(18, y)
        };
        Controls.Add(_cbAutoStart);
        y += 36;

        Controls.Add(new Label
        {
            Text = $"Папка конфигурации: {AppRuntime.DataDirectory}",
            ForeColor = Theme.AccentCyan,
            Font = new Font("Segoe UI", 8.5f),
            AutoEllipsis = true,
            Bounds = new Rectangle(18, y, 474, 22)
        });

        var btnCancel = Theme.CreateButton("Отмена", Theme.BgElevated, Theme.TextPrimary, 110, 38);
        btnCancel.Location = new Point(258, ClientSize.Height - 54);
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.Add(btnCancel);

        var btnSave = Theme.CreateButton("Сохранить", Theme.AccentEmerald, Color.White, 116, 38, bold: true);
        btnSave.FlatAppearance.BorderSize = 0;
        btnSave.Location = new Point(376, ClientSize.Height - 54);
        btnSave.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        Controls.Add(btnSave);

        AcceptButton = btnSave;
        CancelButton = btnCancel;
    }
}
