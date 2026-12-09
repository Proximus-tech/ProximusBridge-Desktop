using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using ProximusBridge.Core;
using ProximusBridge.Models;

namespace ProximusBridge.UI;

public class MainForm : Form
{
    private readonly ConfigRepository _repo;
    private readonly BridgeHttpServer _server;
    private readonly DiscoveryManager _discovery;
    private readonly bool _autoStartLaunch;
    private readonly List<string> _initialFilesToSend;

    private List<PeerDevice> _peers = new();
    private PeerDevice? _selectedPeer;
    private readonly Dictionary<string, string> _peerPinCache = new();
    private bool _forceExit;

    // UI
    private readonly Label _lblHeaderUrl;
    private readonly ListBox _lbPeers;
    private readonly Label _lblTargetTitle;
    private readonly TextBox _tbSendText;
    private readonly Panel _progressPanel;
    private readonly Label _lblProgress;
    private readonly ProgressBar _progressBar;
    private readonly DataGridView _gridReceived;
    private readonly DataGridView _gridMessages;
    private readonly DataGridView _gridShared;
    private readonly NotifyIcon _trayIcon;

    public MainForm(ConfigRepository repo, bool autoStartLaunch, List<string> initialFiles)
    {
        _repo = repo;
        _autoStartLaunch = autoStartLaunch;
        _initialFilesToSend = initialFiles;

        Text = AppRuntime.IsPortable
            ? "ProximusBridge Portable — Локальный обмен (USB)"
            : "ProximusBridge — Локальный мост обмена (Телефон ↔ ТВ ↔ ПК)";
        Icon = Theme.LoadAppIcon();
        BackColor = Theme.BgPrimary;
        ForeColor = Theme.TextPrimary;
        MinimumSize = new Size(880, 610);
        Size = new Size(1020, 680);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;

        DragEnter += OnDragEnter;
        DragDrop += OnDragDrop;

        // Start HTTP server + UDP discovery
        _server = new BridgeHttpServer(_repo);
        int port = _server.Start();
        _server.FileReceived += OnIncomingFile;
        _server.MessageReceived += OnIncomingMessage;
        _server.ProgressChanged += UpdateProgressUi;

        _discovery = new DiscoveryManager(_repo, () => _server.BoundPort);
        _discovery.PeersChanged += OnPeersDiscovered;

        // ==================== ROOT LAYOUT ====================
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(14),
            BackColor = Theme.BgPrimary
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);

        // ROW 0: HEADER
        var header = new Panel { Dock = DockStyle.Fill };
        var lblTitle = Theme.CreateLabel(
            AppRuntime.IsPortable ? "ProximusBridge Portable" : "ProximusBridge",
            15.5f, true, Theme.TextPrimary
        );
        lblTitle.Location = new Point(0, 0);
        header.Controls.Add(lblTitle);

        _lblHeaderUrl = Theme.CreateLabel(
            $"Активен: http://{LanUtils.GetBestLanIp()}:{port}  •  {(AppRuntime.IsPortable ? "Режим USB-флешки" : $"Windows {(Environment.Is64BitProcess ? "64-bit" : "32-bit")}")}",
            9f, false, Theme.AccentCyan
        );
        _lblHeaderUrl.Location = new Point(2, 30);
        header.Controls.Add(_lblHeaderUrl);

        var topButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            WrapContents = false,
            Padding = new Padding(0, 8, 0, 0)
        };

        var btnQr = Theme.CreateButton("QR-код (Веб)", Theme.BgElevated, Theme.AccentCyan, 122, 36, bold: true);
        btnQr.Margin = new Padding(0, 0, 8, 0);
        btnQr.Click += (_, _) =>
        {
            using var dlg = new QrCodeForm(_server.BoundPort, _repo.Data.Settings.PinCode);
            dlg.ShowDialog(this);
        };

        var btnFolder = Theme.CreateButton("Папка файлов", Theme.BgElevated, Theme.TextPrimary, 122, 36);
        btnFolder.Margin = new Padding(0, 0, 8, 0);
        btnFolder.Click += (_, _) => OpenDownloadFolder();

        var btnSettings = Theme.CreateButton("Настройки", Theme.BgElevated, Theme.TextPrimary, 100, 36);
        btnSettings.Margin = new Padding(0, 0, 8, 0);
        btnSettings.Click += (_, _) => OpenSettings();

        var btnTray = Theme.CreateButton("В трей", Theme.BgElevated, Theme.TextSecondary, 78, 36);
        btnTray.Click += (_, _) => HideToTray();

        topButtons.Controls.AddRange(new Control[] { btnQr, btnFolder, btnSettings, btnTray });
        header.Controls.Add(topButtons);
        root.Controls.Add(header, 0, 0);

        // ROW 1: TRANSFER PROGRESS BAR (hidden when idle)
        _progressPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 46,
            BackColor = Theme.BgSurface,
            Padding = new Padding(10, 6, 10, 6),
            Margin = new Padding(0, 0, 0, 8),
            Visible = false
        };
        _lblProgress = Theme.CreateLabel("Передача…", 9f, true, Theme.AccentCyan);
        _lblProgress.Dock = DockStyle.Top;
        _progressBar = new ProgressBar
        {
            Dock = DockStyle.Bottom,
            Height = 12,
            Minimum = 0,
            Maximum = 100,
            Style = ProgressBarStyle.Continuous
        };
        _progressPanel.Controls.Add(_progressBar);
        _progressPanel.Controls.Add(_lblProgress);
        root.Controls.Add(_progressPanel, 0, 1);

        // ROW 2: TWO-COLUMN MAIN AREA (Left: Peers Radar, Right: Send + History Tabs)
        var mainSplit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.BgPrimary
        };
        mainSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 290));
        mainSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(mainSplit, 0, 2);

        // --- LEFT COLUMN: PEERS RADAR ---
        var leftCard = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.BgSurface,
            Padding = new Padding(12),
            Margin = new Padding(0, 4, 12, 0)
        };
        var leftTop = new Panel { Dock = DockStyle.Top, Height = 36 };
        var lblPeersTitle = Theme.CreateLabel("Устройства в сети", 11f, true, Theme.TextPrimary);
        lblPeersTitle.Location = new Point(0, 4);
        leftTop.Controls.Add(lblPeersTitle);

        var btnScan = Theme.CreateButton("Поиск", Theme.BgElevated, Theme.AccentCyan, 68, 28);
        btnScan.Location = new Point(196, 0);
        btnScan.Click += (_, _) => _discovery.TriggerProbe();
        leftTop.Controls.Add(btnScan);

        _lbPeers = new ListBox
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.BgInput,
            ForeColor = Theme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 9.5f),
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 46,
            IntegralHeight = false
        };
        _lbPeers.DrawItem += DrawPeerListItem;
        _lbPeers.SelectedIndexChanged += (_, _) =>
        {
            if (_lbPeers.SelectedIndex >= 0 && _lbPeers.SelectedIndex < _peers.Count)
            {
                _selectedPeer = _peers[_lbPeers.SelectedIndex];
                UpdateTargetTitle();
            }
        };

        var leftBottom = new Panel { Dock = DockStyle.Bottom, Height = 84, Padding = new Padding(0, 8, 0, 0) };
        var btnBrowseRemote = Theme.CreateButton("Файлы устройства (скачать)", Theme.BgElevated, Theme.AccentCyan, 264, 34, bold: true);
        btnBrowseRemote.Dock = DockStyle.Top;
        btnBrowseRemote.Click += async (_, _) => await BrowseSelectedPeerFilesAsync();

        var btnAddManual = Theme.CreateButton("+ Добавить по IP-адресу", Theme.BgElevated, Theme.TextPrimary, 264, 34);
        btnAddManual.Dock = DockStyle.Bottom;
        btnAddManual.Click += async (_, _) => await AddManualPeerDialogAsync();

        leftBottom.Controls.Add(btnBrowseRemote);
        leftBottom.Controls.Add(btnAddManual);

        leftCard.Controls.Add(_lbPeers);
        leftCard.Controls.Add(leftBottom);
        leftCard.Controls.Add(leftTop);
        mainSplit.Controls.Add(leftCard, 0, 0);

        // --- RIGHT COLUMN: SEND PANEL + TABS ---
        var rightStack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 4, 0, 0),
            BackColor = Theme.BgPrimary
        };
        rightStack.RowStyles.Add(new RowStyle(SizeType.Absolute, 196));
        rightStack.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        mainSplit.Controls.Add(rightStack, 1, 0);

        // RIGHT TOP: QUICK SEND & DRAG-DROP CARD
        var sendCard = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.BgSurface,
            Padding = new Padding(12),
            Margin = new Padding(0, 0, 0, 10)
        };

        _lblTargetTitle = Theme.CreateLabel("Выберите устройство слева или перетащите файлы в окно", 10.5f, true, Theme.TextPrimary);
        _lblTargetTitle.Dock = DockStyle.Top;
        _lblTargetTitle.Height = 24;

        var sendBtns = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 42,
            WrapContents = false,
            Padding = new Padding(0, 4, 0, 4)
        };

        var btnSendFiles = Theme.CreateButton("Отправить файлы…", Theme.AccentEmerald, Color.White, 168, 34, bold: true);
        btnSendFiles.FlatAppearance.BorderSize = 0;
        btnSendFiles.Margin = new Padding(0, 0, 8, 0);
        btnSendFiles.Click += async (_, _) => await PickAndSendFilesAsync();

        var btnAddShared = Theme.CreateButton("+ В общий ящик (для скачивания)", Theme.BgElevated, Theme.AccentCyan, 232, 34);
        btnAddShared.Margin = new Padding(0, 0, 8, 0);
        btnAddShared.Click += (_, _) => PickAndShareFiles();

        var lblDropHint = Theme.CreateLabel("или перетащите файлы мышкой сюда", 8.5f, false, Theme.TextMuted);
        lblDropHint.Margin = new Padding(6, 9, 0, 0);

        sendBtns.Controls.AddRange(new Control[] { btnSendFiles, btnAddShared, lblDropHint });

        var textRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(0, 4, 0, 0)
        };
        textRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        textRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 146));

        _tbSendText = new TextBox
        {
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            BackColor = Theme.BgInput,
            ForeColor = Theme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 9.5f),
            PlaceholderText = "Введите ссылку, пароль, прокси или текст (Ctrl+Enter для отправки)…"
        };
        _tbSendText.KeyDown += async (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                await SendTextBoxAsync();
            }
        };

        var textBtnStack = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 0, 0) };
        var btnSendText = Theme.CreateButton("Отправить текст", Theme.BgElevated, Theme.AccentCyan, 134, 38, bold: true);
        btnSendText.Dock = DockStyle.Top;
        btnSendText.Click += async (_, _) => await SendTextBoxAsync();

        var btnFromClip = Theme.CreateButton("Из буфера", Theme.BgElevated, Theme.TextPrimary, 134, 34);
        btnFromClip.Dock = DockStyle.Bottom;
        btnFromClip.Click += (_, _) =>
        {
            if (Clipboard.ContainsText()) _tbSendText.Text = Clipboard.GetText();
        };
        textBtnStack.Controls.Add(btnSendText);
        textBtnStack.Controls.Add(btnFromClip);

        textRow.Controls.Add(_tbSendText, 0, 0);
        textRow.Controls.Add(textBtnStack, 1, 0);

        sendCard.Controls.Add(textRow);
        sendCard.Controls.Add(sendBtns);
        sendCard.Controls.Add(_lblTargetTitle);
        rightStack.Controls.Add(sendCard, 0, 0);

        // RIGHT BOTTOM: TABS (Received Files | Messages | Shared Shelf)
        var tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 9.5f)
        };

        // TAB 1: Received Files
        var tabReceived = new TabPage("Полученные файлы") { BackColor = Theme.BgSurface, Padding = new Padding(8) };
        _gridReceived = Theme.CreateStyledGrid();
        _gridReceived.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColName", HeaderText = "Файл", FillWeight = 44 });
        _gridReceived.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColSize", HeaderText = "Размер", FillWeight = 16 });
        _gridReceived.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColSender", HeaderText = "От кого", FillWeight = 24 });
        _gridReceived.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColTime", HeaderText = "Время", FillWeight = 14 });
        _gridReceived.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenSelectedReceivedFile(); };

        var recBtns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 6, 0, 0) };
        var btnRecOpen = Theme.CreateButton("Открыть", Theme.AccentEmerald, Color.White, 100, 32, bold: true);
        btnRecOpen.FlatAppearance.BorderSize = 0;
        btnRecOpen.Margin = new Padding(0, 0, 6, 0);
        btnRecOpen.Click += (_, _) => OpenSelectedReceivedFile();

        var btnRecReveal = Theme.CreateButton("Показать в папке", Theme.BgElevated, Theme.AccentCyan, 140, 32);
        btnRecReveal.Margin = new Padding(0, 0, 6, 0);
        btnRecReveal.Click += (_, _) => RevealSelectedReceivedFile();

        var btnRecRemove = Theme.CreateButton("Убрать из списка", Theme.BgElevated, Theme.AccentRed, 130, 32);
        btnRecRemove.Click += (_, _) => RemoveSelectedFileFromGrid(_gridReceived);

        recBtns.Controls.AddRange(new Control[] { btnRecOpen, btnRecReveal, btnRecRemove });
        tabReceived.Controls.Add(_gridReceived);
        tabReceived.Controls.Add(recBtns);
        tabs.TabPages.Add(tabReceived);

        // TAB 2: Messages
        var tabMsgs = new TabPage("Текст и ссылки") { BackColor = Theme.BgSurface, Padding = new Padding(8) };
        _gridMessages = Theme.CreateStyledGrid();
        _gridMessages.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColText", HeaderText = "Сообщение / Ссылка", FillWeight = 58 });
        _gridMessages.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColSender", HeaderText = "Устройство", FillWeight = 26 });
        _gridMessages.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColTime", HeaderText = "Время", FillWeight = 14 });
        _gridMessages.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) CopySelectedMessage(); };

        var msgBtns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 6, 0, 0) };
        var btnMsgCopy = Theme.CreateButton("Копировать", Theme.AccentEmerald, Color.White, 114, 32, bold: true);
        btnMsgCopy.FlatAppearance.BorderSize = 0;
        btnMsgCopy.Margin = new Padding(0, 0, 6, 0);
        btnMsgCopy.Click += (_, _) => CopySelectedMessage();

        var btnMsgOpen = Theme.CreateButton("Открыть ссылку", Theme.BgElevated, Theme.AccentCyan, 134, 32);
        btnMsgOpen.Margin = new Padding(0, 0, 6, 0);
        btnMsgOpen.Click += (_, _) => OpenSelectedMessageUrl();

        var btnMsgDel = Theme.CreateButton("Удалить", Theme.BgElevated, Theme.AccentRed, 96, 32);
        btnMsgDel.Click += (_, _) => DeleteSelectedMessage();

        msgBtns.Controls.AddRange(new Control[] { btnMsgCopy, btnMsgOpen, btnMsgDel });
        tabMsgs.Controls.Add(_gridMessages);
        tabMsgs.Controls.Add(msgBtns);
        tabs.TabPages.Add(tabMsgs);

        // TAB 3: Shared Shelf (pullable by TV/Phone/Browser)
        var tabShared = new TabPage("Общий ящик (для ТВ / телефона)") { BackColor = Theme.BgSurface, Padding = new Padding(8) };
        _gridShared = Theme.CreateStyledGrid();
        _gridShared.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColName", HeaderText = "Файл", FillWeight = 38 });
        _gridShared.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColSize", HeaderText = "Размер", FillWeight = 14 });
        _gridShared.Columns.Add(new DataGridViewTextBoxColumn { Name = "ColPath", HeaderText = "Путь на ПК", FillWeight = 48 });

        var shBtns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 6, 0, 0) };
        var btnShAdd = Theme.CreateButton("+ Добавить файлы", Theme.BgElevated, Theme.AccentEmerald, 150, 32, bold: true);
        btnShAdd.Margin = new Padding(0, 0, 6, 0);
        btnShAdd.Click += (_, _) => PickAndShareFiles();

        var btnShRemove = Theme.CreateButton("Убрать из общего доступа", Theme.BgElevated, Theme.AccentRed, 185, 32);
        btnShRemove.Click += (_, _) => RemoveSelectedFileFromGrid(_gridShared);

        shBtns.Controls.AddRange(new Control[] { btnShAdd, btnShRemove });
        tabShared.Controls.Add(_gridShared);
        tabShared.Controls.Add(shBtns);
        tabs.TabPages.Add(tabShared);

        rightStack.Controls.Add(tabs, 0, 1);

        // ==================== SYSTEM TRAY ====================
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Открыть ProximusBridge", null, (_, _) => RestoreFromTray());
        trayMenu.Items.Add("Открыть папку файлов", null, (_, _) => OpenDownloadFolder());
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("Выход", null, (_, _) => { _forceExit = true; Close(); });

        _trayIcon = new NotifyIcon
        {
            Icon = Theme.LoadAppIcon(),
            Text = $"ProximusBridge (порт {port})",
            Visible = true,
            ContextMenuStrip = trayMenu
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();

        FormClosing += OnFormClosing;
        Shown += OnFormShown;

        RefreshAllGrids();
        _discovery.Start();
        _discovery.NotifyManualListChanged();
    }

    private void OnFormShown(object? sender, EventArgs e)
    {
        if (!AppRuntime.IsPortable)
            ConfigRepository.SetAutostart(_repo.Data.Settings.AutoStartWithWindows);

        if (_autoStartLaunch && _repo.Data.Settings.MinimizeToTray)
            HideToTray();

        if (_initialFilesToSend.Count > 0)
        {
            MessageBox.Show(
                this,
                $"Добавлено файлов для передачи: {_initialFilesToSend.Count}.\nВыберите устройство слева и нажмите «Отправить файлы» или перетащите их снова.",
                "ProximusBridge",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information
            );
        }
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_forceExit && _repo.Data.Settings.MinimizeToTray && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        _discovery.Dispose();
        _server.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
    }

    private void HideToTray() { Hide(); ShowInTaskbar = false; }
    private void RestoreFromTray() { Show(); ShowInTaskbar = true; WindowState = FormWindowState.Normal; Activate(); }

    // ==================== PEER LIST & RENDERING ====================

    private void DrawPeerListItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _peers.Count) return;
        var peer = _peers[e.Index];
        bool selected = (e.State & DrawItemState.Selected) != 0;

        using var bg = new SolidBrush(selected ? Theme.BgSelected : Theme.BgInput);
        e.Graphics.FillRectangle(bg, e.Bounds);

        using var pen = new Pen(selected ? Theme.AccentEmerald : Theme.BorderSubtle);
        e.Graphics.DrawRectangle(pen, e.Bounds.X + 2, e.Bounds.Y + 2, e.Bounds.Width - 5, e.Bounds.Height - 5);

        string line1 = $"{peer.PlatformTag()} {peer.Name}" + (peer.PinRequired ? " [PIN]" : "");
        string line2 = $"{peer.PlatformLabel()} • {peer.Ip}:{peer.Port}";

        using var f1 = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        using var f2 = new Font("Segoe UI", 8.2f);
        using var b1 = new SolidBrush(Theme.TextPrimary);
        using var b2 = new SolidBrush(Theme.TextSecondary);

        e.Graphics.DrawString(line1, f1, b1, e.Bounds.X + 10, e.Bounds.Y + 6);
        e.Graphics.DrawString(line2, f2, b2, e.Bounds.X + 10, e.Bounds.Y + 25);
    }

    private void OnPeersDiscovered(List<PeerDevice> list)
    {
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => OnPeersDiscovered(list)));
            return;
        }

        string? prevId = _selectedPeer?.Id;
        _peers = list;

        _lbPeers.BeginUpdate();
        _lbPeers.Items.Clear();
        int selIdx = -1;
        for (int i = 0; i < _peers.Count; i++)
        {
            _lbPeers.Items.Add(_peers[i].Name);
            if (_peers[i].Id == prevId) selIdx = i;
        }
        if (selIdx < 0 && _peers.Count > 0) selIdx = 0;
        if (selIdx >= 0)
        {
            _lbPeers.SelectedIndex = selIdx;
            _selectedPeer = _peers[selIdx];
        }
        else
        {
            _selectedPeer = null;
        }
        _lbPeers.EndUpdate();
        UpdateTargetTitle();
    }

    private void UpdateTargetTitle()
    {
        _lblTargetTitle.Text = _selectedPeer != null
            ? $"Получатель: {_selectedPeer.PlatformTag()} {_selectedPeer.Name} ({_selectedPeer.Ip}:{_selectedPeer.Port})"
            : "Устройства не найдены — запустите ProximusBridge на телефоне/ТВ или откройте «QR-код»";
    }

    // ==================== INCOMING EVENTS ====================

    private void OnIncomingFile(BridgeFileItem item)
    {
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => OnIncomingFile(item)));
            return;
        }
        RefreshAllGrids();
        _trayIcon.ShowBalloonTip(
            3000,
            $"Получен файл от {item.Sender}",
            $"{item.Name} ({FormatUtils.FormatSize(item.Size)})",
            ToolTipIcon.Info
        );
    }

    private void OnIncomingMessage(BridgeMessage msg)
    {
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => OnIncomingMessage(msg)));
            return;
        }
        RefreshAllGrids();
        if (_repo.Data.Settings.AutoCopyText)
        {
            try { Clipboard.SetText(msg.Text); } catch { }
        }
        var preview = msg.Text.Length > 80 ? msg.Text[..80] + "…" : msg.Text;
        _trayIcon.ShowBalloonTip(
            3000,
            $"Текст от {msg.Sender}" + (_repo.Data.Settings.AutoCopyText ? " (скопирован)" : ""),
            preview,
            ToolTipIcon.Info
        );
    }

    private void UpdateProgressUi(TransferProgress p)
    {
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => UpdateProgressUi(p)));
            return;
        }
        _progressPanel.Visible = p.Active;
        _lblProgress.Text = p.Label;
        _progressBar.Value = Math.Clamp(p.Percent, 0, 100);
    }

    // ==================== SEND & PULL ====================

    private bool EnsurePeerPin(PeerDevice peer, out string pin)
    {
        pin = string.Empty;
        if (!peer.PinRequired) return true;
        if (_peerPinCache.TryGetValue(peer.Id, out var cached) && !string.IsNullOrWhiteSpace(cached))
        {
            pin = cached;
            return true;
        }

        using var prompt = new Form
        {
            Text = $"PIN-код для {peer.Name}",
            BackColor = Theme.BgPrimary,
            ForeColor = Theme.TextPrimary,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(340, 130)
        };
        var tb = Theme.CreateTextBox("Введите PIN-код");
        tb.Bounds = new Rectangle(18, 22, 304, 28);
        var ok = Theme.CreateButton("Подтвердить", Theme.AccentEmerald, Color.White, 120, 34, bold: true);
        ok.FlatAppearance.BorderSize = 0;
        ok.Location = new Point(202, 74);
        ok.Click += (_, _) => { prompt.DialogResult = DialogResult.OK; prompt.Close(); };
        prompt.Controls.AddRange(new Control[] { tb, ok });
        prompt.AcceptButton = ok;

        if (prompt.ShowDialog(this) == DialogResult.OK)
        {
            pin = tb.Text.Trim();
            _peerPinCache[peer.Id] = pin;
            return true;
        }
        return false;
    }

    private async Task SendTextBoxAsync()
    {
        string text = _tbSendText.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;
        if (_selectedPeer == null)
        {
            MessageBox.Show(this, "Выберите устройство в списке слева (или воспользуйтесь кнопкой «QR-код»).", "ProximusBridge", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!EnsurePeerPin(_selectedPeer, out string pin)) return;

        var res = await BridgeClient.SendTextAsync(_selectedPeer, text, _repo.Data.Settings.DeviceName, pin);
        if (res.Ok)
        {
            _repo.AddMessage(new BridgeMessage { Text = text, Sender = $"→ {_selectedPeer.Name}", IsOutgoing = true });
            _tbSendText.Clear();
            RefreshAllGrids();
        }
        else
        {
            if (res.Error.Contains("PIN")) _peerPinCache.Remove(_selectedPeer.Id);
            MessageBox.Show(this, $"Не удалось отправить текст: {res.Error}", "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task PickAndSendFilesAsync()
    {
        if (_selectedPeer == null)
        {
            MessageBox.Show(this, "Сначала выберите устройство в списке слева.", "ProximusBridge", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var ofd = new OpenFileDialog
        {
            Title = $"Отправить файлы на {_selectedPeer.Name}",
            Multiselect = true
        };
        if (ofd.ShowDialog(this) == DialogResult.OK && ofd.FileNames.Length > 0)
        {
            await SendFilePathsAsync(_selectedPeer, ofd.FileNames);
        }
    }

    private async Task SendFilePathsAsync(PeerDevice peer, IEnumerable<string> paths)
    {
        if (!EnsurePeerPin(peer, out string pin)) return;
        int okCount = 0;
        string? lastErr = null;
        string myName = _repo.Data.Settings.DeviceName;

        foreach (var path in paths)
        {
            if (!File.Exists(path)) continue;
            var res = await BridgeClient.SendFileAsync(peer, path, myName, pin, UpdateProgressUi);
            if (res.Ok) okCount++;
            else
            {
                lastErr = res.Error;
                if (res.Error.Contains("PIN"))
                {
                    _peerPinCache.Remove(peer.Id);
                    break;
                }
            }
        }

        if (okCount > 0)
        {
            _trayIcon.ShowBalloonTip(2500, "ProximusBridge", $"Отправлено на {peer.Name}: {okCount} ф.", ToolTipIcon.Info);
        }
        if (lastErr != null)
        {
            MessageBox.Show(this, $"Ошибка при передаче: {lastErr}", "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void PickAndShareFiles()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "Добавить файлы в общий ящик (для скачивания с телефона/ТВ)",
            Multiselect = true
        };
        if (ofd.ShowDialog(this) == DialogResult.OK)
        {
            AddFilesToSharedShelf(ofd.FileNames);
        }
    }

    private void AddFilesToSharedShelf(IEnumerable<string> paths)
    {
        string myName = _repo.Data.Settings.DeviceName;
        int count = 0;
        foreach (var p in paths)
        {
            if (!File.Exists(p)) continue;
            var fi = new FileInfo(p);
            _repo.AddFile(new BridgeFileItem
            {
                Name = fi.Name,
                Size = fi.Length,
                Sender = myName,
                IsShared = true,
                LocalPath = fi.FullName
            });
            count++;
        }
        if (count > 0) RefreshAllGrids();
    }

    private async Task BrowseSelectedPeerFilesAsync()
    {
        if (_selectedPeer == null)
        {
            MessageBox.Show(this, "Выберите устройство в списке слева.", "ProximusBridge", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!EnsurePeerPin(_selectedPeer, out string pin)) return;

        var res = await BridgeClient.FetchRemoteFilesAsync(_selectedPeer, pin);
        if (!res.Ok)
        {
            if (res.Error.Contains("PIN")) _peerPinCache.Remove(_selectedPeer.Id);
            MessageBox.Show(this, $"Не удалось получить список файлов: {res.Error}", "Ошибка", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (res.Files.Count == 0)
        {
            MessageBox.Show(this, $"На устройстве «{_selectedPeer.Name}» пока нет файлов для скачивания.", "Файлы устройства", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new RemoteFilesForm(
            _selectedPeer,
            res.Files,
            _repo.DownloadDirectory,
            pin,
            UpdateProgressUi,
            saved =>
            {
                _repo.AddFile(saved);
                RefreshAllGrids();
            }
        );
        dlg.ShowDialog(this);
    }

    private async Task AddManualPeerDialogAsync()
    {
        using var dlg = new Form
        {
            Text = "Добавить устройство по IP-адресу",
            Icon = Theme.LoadAppIcon(),
            BackColor = Theme.BgPrimary,
            ForeColor = Theme.TextPrimary,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(370, 185)
        };

        var lbl1 = Theme.CreateLabel("IP-адрес устройства (например: 192.168.1.50)");
        lbl1.Location = new Point(18, 14);
        var tbIp = Theme.CreateTextBox("192.168.1.50");
        tbIp.Bounds = new Rectangle(18, 36, 334, 28);

        var lbl2 = Theme.CreateLabel("Порт (по умолчанию 47556)");
        lbl2.Location = new Point(18, 74);
        var tbPort = Theme.CreateTextBox("47556");
        tbPort.Text = DiscoveryManager.DefaultHttpPort.ToString();
        tbPort.Bounds = new Rectangle(18, 96, 140, 28);

        var btnOk = Theme.CreateButton("Добавить", Theme.AccentEmerald, Color.White, 120, 34, bold: true);
        btnOk.FlatAppearance.BorderSize = 0;
        btnOk.Location = new Point(232, 136);
        btnOk.Click += (_, _) => { dlg.DialogResult = DialogResult.OK; dlg.Close(); };

        dlg.Controls.AddRange(new Control[] { lbl1, tbIp, lbl2, tbPort, btnOk });
        dlg.AcceptButton = btnOk;

        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string ip = tbIp.Text.Trim();
        int port = int.TryParse(tbPort.Text.Trim(), out int p) && p is >= 1 and <= 65535 ? p : DiscoveryManager.DefaultHttpPort;
        if (string.IsNullOrEmpty(ip)) return;

        var probed = await BridgeClient.ProbeDeviceAsync(ip, port);
        var peer = probed ?? new PeerDevice
        {
            Id = $"manual_{ip}:{port}",
            Name = ip,
            Platform = "android",
            Ip = ip,
            Port = port,
            IsManual = true
        };
        _repo.AddManualPeer(peer);
        _selectedPeer = peer;
        _discovery.NotifyManualListChanged();
    }

    // ==================== DRAG & DROP ====================

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            e.Effect = DragDropEffects.Copy;
    }

    private async void OnDragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] dropped || dropped.Length == 0) return;
        var files = dropped.Where(File.Exists).ToList();
        if (files.Count == 0) return;

        if (_selectedPeer != null)
        {
            await SendFilePathsAsync(_selectedPeer, files);
        }
        else
        {
            var ans = MessageBox.Show(
                this,
                $"Нет выбранного устройства в сети. Добавить перетащенные файлы ({files.Count}) в «Общий ящик», чтобы их можно было скачать с телефона или ТВ по QR-коду?",
                "ProximusBridge",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question
            );
            if (ans == DialogResult.Yes) AddFilesToSharedShelf(files);
        }
    }

    // ==================== GRID ACTIONS & SETTINGS ====================

    private void RefreshAllGrids()
    {
        if (InvokeRequired)
        {
            BeginInvoke(new Action(RefreshAllGrids));
            return;
        }

        var files = _repo.GetFilesSnapshot();
        _gridReceived.Rows.Clear();
        _gridShared.Rows.Clear();

        foreach (var f in files)
        {
            if (f.IsShared)
            {
                int r = _gridShared.Rows.Add(f.Name, FormatUtils.FormatSize(f.Size), f.LocalPath);
                _gridShared.Rows[r].Tag = f;
            }
            else
            {
                int r = _gridReceived.Rows.Add(f.Name, FormatUtils.FormatSize(f.Size), f.Sender, FormatUtils.FormatTime(f.TimestampMs));
                _gridReceived.Rows[r].Tag = f;
            }
        }

        var msgs = _repo.GetMessagesSnapshot();
        _gridMessages.Rows.Clear();
        foreach (var m in msgs)
        {
            int r = _gridMessages.Rows.Add(m.Text, m.Sender, FormatUtils.FormatTime(m.TimestampMs));
            _gridMessages.Rows[r].Tag = m;
        }
    }

    private void OpenSelectedReceivedFile()
    {
        if (_gridReceived.SelectedRows.Count == 0 || _gridReceived.SelectedRows[0].Tag is not BridgeFileItem item) return;
        if (!File.Exists(item.LocalPath))
        {
            MessageBox.Show(this, "Файл перемещён или удалён с диска.", "ProximusBridge", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        try { Process.Start(new ProcessStartInfo(item.LocalPath) { UseShellExecute = true }); } catch { }
    }

    private void RevealSelectedReceivedFile()
    {
        if (_gridReceived.SelectedRows.Count == 0 || _gridReceived.SelectedRows[0].Tag is not BridgeFileItem item) return;
        if (File.Exists(item.LocalPath))
            try { Process.Start("explorer.exe", $"/select,\"{item.LocalPath}\""); } catch { }
        else
            OpenDownloadFolder();
    }

    private void RemoveSelectedFileFromGrid(DataGridView grid)
    {
        if (grid.SelectedRows.Count == 0 || grid.SelectedRows[0].Tag is not BridgeFileItem item) return;
        _repo.RemoveFile(item.Id);
        RefreshAllGrids();
    }

    private void CopySelectedMessage()
    {
        if (_gridMessages.SelectedRows.Count == 0 || _gridMessages.SelectedRows[0].Tag is not BridgeMessage m) return;
        try { Clipboard.SetText(m.Text); } catch { }
    }

    private void OpenSelectedMessageUrl()
    {
        if (_gridMessages.SelectedRows.Count == 0 || _gridMessages.SelectedRows[0].Tag is not BridgeMessage m) return;
        var url = FormatUtils.ExtractFirstUrl(m.Text);
        if (url != null)
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        else
            MessageBox.Show(this, "В этом сообщении не найдено веб-ссылки (http/https).", "ProximusBridge", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void DeleteSelectedMessage()
    {
        if (_gridMessages.SelectedRows.Count == 0 || _gridMessages.SelectedRows[0].Tag is not BridgeMessage m) return;
        _repo.RemoveMessage(m.Id);
        RefreshAllGrids();
    }

    private void OpenDownloadFolder()
    {
        try { Process.Start(new ProcessStartInfo(_repo.DownloadDirectory) { UseShellExecute = true }); } catch { }
    }

    private void OpenSettings()
    {
        using var dlg = new SettingsForm(_repo.Data.Settings);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            if (!string.IsNullOrWhiteSpace(dlg.DeviceName)) _repo.Data.Settings.DeviceName = dlg.DeviceName;
            _repo.Data.Settings.PinCode = dlg.PinCode;
            if (!string.IsNullOrWhiteSpace(dlg.DownloadDir)) _repo.Data.Settings.DownloadDir = dlg.DownloadDir;
            _repo.Data.Settings.AutoCopyText = dlg.AutoCopyText;
            _repo.Data.Settings.MinimizeToTray = dlg.MinimizeToTray;
            _repo.Data.Settings.AutoStartWithWindows = dlg.AutoStartWithWindows;
            _repo.Save();

            if (!AppRuntime.IsPortable)
                ConfigRepository.SetAutostart(dlg.AutoStartWithWindows);

            _discovery.TriggerProbe();
            _lblHeaderUrl.Text = $"Активен: http://{LanUtils.GetBestLanIp()}:{_server.BoundPort}  •  " +
                (string.IsNullOrWhiteSpace(_repo.Data.Settings.PinCode) ? "Без PIN" : $"PIN: {_repo.Data.Settings.PinCode}");
        }
    }
}
