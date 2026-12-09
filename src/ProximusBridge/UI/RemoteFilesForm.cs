using System.Drawing;
using System.Windows.Forms;
using ProximusBridge.Core;
using ProximusBridge.Models;

namespace ProximusBridge.UI;

public class RemoteFilesForm : Form
{
    private readonly PeerDevice _peer;
    private readonly List<RemoteFileItem> _items;
    private readonly string _destDir;
    private readonly string _pin;
    private readonly Action<TransferProgress> _onProgress;
    private readonly Action<BridgeFileItem> _onDownloaded;
    private readonly DataGridView _grid;

    public RemoteFilesForm(
        PeerDevice peer,
        List<RemoteFileItem> items,
        string destDir,
        string pin,
        Action<TransferProgress> onProgress,
        Action<BridgeFileItem> onDownloaded)
    {
        _peer = peer;
        _items = items;
        _destDir = destDir;
        _pin = pin;
        _onProgress = onProgress;
        _onDownloaded = onDownloaded;

        Text = $"Файлы на {peer.Name} ({peer.Ip}) — Скачать на компьютер";
        Icon = Theme.LoadAppIcon();
        BackColor = Theme.BgPrimary;
        ForeColor = Theme.TextPrimary;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(680, 460);

        var topPanel = new Panel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(14, 10, 14, 6) };
        var lbl = Theme.CreateLabel($"Доступно файлов на {peer.Name}: {items.Count}. Выберите файл и нажмите «Скачать на ПК».", 9.5f, false, Theme.TextSecondary);
        lbl.Location = new Point(14, 12);
        topPanel.Controls.Add(lbl);
        Controls.Add(topPanel);

        _grid = Theme.CreateStyledGrid();
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColName", HeaderText = "Файл", FillWeight = 46 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColSize", HeaderText = "Размер", FillWeight = 16 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColType", HeaderText = "Тип", FillWeight = 16 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColSender", HeaderText = "Источник", FillWeight = 22 });

        foreach (var f in items)
        {
            int idx = _grid.Rows.Add(
                f.Name,
                FormatUtils.FormatSize(f.Size),
                f.IsShared ? "Общий" : "Получен",
                f.Sender
            );
            _grid.Rows[idx].Tag = f;
        }
        _grid.CellDoubleClick += async (_, e) => { if (e.RowIndex >= 0) await DownloadSelectedAsync(); };

        var gridHolder = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 4, 14, 8) };
        gridHolder.Controls.Add(_grid);
        Controls.Add(gridHolder);

        var bottomPanel = new Panel { Dock = DockStyle.Bottom, Height = 54, Padding = new Padding(14, 8, 14, 8) };
        var btnDownload = Theme.CreateButton("Скачать выбранный на ПК", Theme.AccentEmerald, Color.White, 210, 36, bold: true);
        btnDownload.FlatAppearance.BorderSize = 0;
        btnDownload.Location = new Point(14, 9);
        btnDownload.Click += async (_, _) => await DownloadSelectedAsync();

        var btnClose = Theme.CreateButton("Закрыть", Theme.BgElevated, Theme.TextPrimary, 100, 36);
        btnClose.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        btnClose.Location = new Point(550, 9);
        btnClose.Click += (_, _) => Close();

        bottomPanel.Controls.Add(btnDownload);
        bottomPanel.Controls.Add(btnClose);
        Controls.Add(bottomPanel);
    }

    private async Task DownloadSelectedAsync()
    {
        if (_grid.SelectedRows.Count == 0 || _grid.SelectedRows[0].Tag is not RemoteFileItem chosen)
            return;

        Enabled = false;
        try
        {
            var res = await BridgeClient.DownloadRemoteFileAsync(_peer, chosen, _destDir, _pin, _onProgress);
            if (res.Ok && res.Saved != null)
            {
                _onDownloaded(res.Saved);
                MessageBox.Show(this, $"Файл скачан:\n{res.Saved.LocalPath}", "Готово", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(this, $"Ошибка скачивания: {res.Error}", "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            Enabled = true;
        }
    }
}
