using System.Drawing;
using System.Windows.Forms;
using ProximusBridge.Core;
using QRCoder;

namespace ProximusBridge.UI;

public class QrCodeForm : Form
{
    private readonly int _port;
    private readonly string _pin;
    private readonly ComboBox _cbAdapters;
    private readonly PictureBox _pbQr;
    private readonly TextBox _tbUrl;

    public QrCodeForm(int port, string pin)
    {
        _port = port;
        _pin = pin;

        Text = "Веб-доступ по QR-коду (без установки приложения)";
        Icon = Theme.LoadAppIcon();
        BackColor = Theme.BgPrimary;
        ForeColor = Theme.TextPrimary;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(420, 505);

        int y = 16;

        var lblTitle = Theme.CreateLabel("Отсканируйте камерой телефона", 12f, true, Theme.TextPrimary);
        lblTitle.Location = new Point(20, y);
        Controls.Add(lblTitle);
        y += 28;

        var lblSub = new Label
        {
            Text = "Откроется веб-интерфейс в вашей Wi-Fi сети — можно отправлять файлы на ПК, скачивать файлы с ПК и обмениваться текстом.",
            ForeColor = Theme.TextSecondary,
            Font = new Font("Segoe UI", 9f),
            Bounds = new Rectangle(20, y, 380, 36)
        };
        Controls.Add(lblSub);
        y += 42;

        var lblNet = Theme.CreateLabel("Сетевой интерфейс (если телефон не открывает, выберите другой):", 8.5f, false, Theme.TextSecondary);
        lblNet.Location = new Point(20, y);
        Controls.Add(lblNet);
        y += 20;

        _cbAdapters = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Theme.BgInput,
            ForeColor = Theme.TextPrimary,
            Font = new Font("Segoe UI", 9.5f),
            Bounds = new Rectangle(20, y, 380, 28)
        };
        foreach (var opt in LanUtils.GetAllLanIps())
            _cbAdapters.Items.Add(opt);
        if (_cbAdapters.Items.Count > 0) _cbAdapters.SelectedIndex = 0;
        _cbAdapters.SelectedIndexChanged += (_, _) => RenderQr();
        Controls.Add(_cbAdapters);
        y += 38;

        _pbQr = new PictureBox
        {
            Size = new Size(240, 240),
            Location = new Point(90, y),
            BackColor = Color.White,
            SizeMode = PictureBoxSizeMode.Zoom,
            Padding = new Padding(8)
        };
        Controls.Add(_pbQr);
        y += 252;

        _tbUrl = Theme.CreateTextBox();
        _tbUrl.ReadOnly = true;
        _tbUrl.TextAlign = HorizontalAlignment.Center;
        _tbUrl.ForeColor = Theme.AccentCyan;
        _tbUrl.Font = new Font("Consolas", 11f, FontStyle.Bold);
        _tbUrl.Bounds = new Rectangle(20, y, 380, 28);
        Controls.Add(_tbUrl);
        y += 36;

        if (!string.IsNullOrWhiteSpace(_pin))
        {
            var lblPin = Theme.CreateLabel($"PIN-код для входа: {_pin}", 10f, true, Theme.AccentAmber);
            lblPin.Location = new Point(20, y);
            Controls.Add(lblPin);
            y += 26;
        }

        var btnCopy = Theme.CreateButton("Копировать адрес", Theme.BgElevated, Theme.AccentCyan, 184, 36);
        btnCopy.Location = new Point(20, ClientSize.Height - 52);
        btnCopy.Click += (_, _) =>
        {
            Clipboard.SetText(_tbUrl.Text);
            MessageBox.Show(this, "Адрес скопирован в буфер обмена.", "ProximusBridge", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        Controls.Add(btnCopy);

        var btnClose = Theme.CreateButton("Закрыть", Theme.BgElevated, Theme.TextPrimary, 184, 36);
        btnClose.Location = new Point(216, ClientSize.Height - 52);
        btnClose.Click += (_, _) => Close();
        Controls.Add(btnClose);

        RenderQr();
    }

    private void RenderQr()
    {
        var ip = (_cbAdapters.SelectedItem as AdapterIpOption)?.Ip ?? LanUtils.GetBestLanIp();
        string url = $"http://{ip}:{_port}";
        _tbUrl.Text = url;

        try
        {
            using var gen = new QRCodeGenerator();
            using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
            using var pngQr = new PngByteQRCode(data);
            byte[] pngBytes = pngQr.GetGraphic(10);
            using var ms = new MemoryStream(pngBytes);
            using var tempImg = Image.FromStream(ms);
            var old = _pbQr.Image;
            _pbQr.Image = new Bitmap(tempImg);
            old?.Dispose();
        }
        catch { }
    }
}
