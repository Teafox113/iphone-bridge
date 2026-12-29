using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using QRCoder;

namespace IPhoneBridge.Windows;

public sealed partial class Form1 : Form
{
    private const string Product = "iPhone Bridge";
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "floofyfox", "Phone Bridge", "settings.json");
    private readonly LocalTransferServer _server = new();
    private readonly Panel _scroll = new() { Dock = DockStyle.Fill, AutoScroll = true };
    private readonly Panel _page = new();
    private readonly ToolTip _tips = new() { ShowAlways = true, AutoPopDelay = 10000 };
    private readonly ContextMenuStrip _networkMenu = new();
    private readonly List<BridgeButton> _swatches = [];
    private readonly List<BridgeButton> _buttons = [];
    private readonly List<Label> _labels = [];
    private readonly List<Font> _fonts = [];
    private readonly BridgePanel _receiver = new(), _folder = new(), _history = new();
    private readonly PictureBox _brand = new() { SizeMode = PictureBoxSizeMode.Zoom, TabStop = false };
    private readonly Panel _slot = new();
    private readonly TransferTube _tube = new();
    private readonly PictureBox _qr = new() { SizeMode = PictureBoxSizeMode.CenterImage, BackColor = Color.White };
    private readonly ListBox _files = new()
    {
        BorderStyle = BorderStyle.None, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed,
        AccessibleName = "最近收到的檔案", AccessibleDescription = "雙擊檔案或按 Enter 開啟，按 Ctrl + Enter 在資料夾中顯示。"
    };
    private readonly System.Windows.Forms.Timer _noticeTimer = new() { Interval = 4200 };
    private readonly System.Windows.Forms.Timer _batchTimer = new() { Interval = 1800 };
    private readonly System.Windows.Forms.Timer _networkTimer = new() { Interval = 1200 };
    private Label _title = null!, _subtitle = null!, _skin = null!, _status = null!, _heading = null!, _detail = null!,
        _tubeTitle = null!, _tubeDetail = null!, _percent = null!, _address = null!, _code = null!, _manual = null!,
        _path = null!, _folderTitle = null!, _historyTitle = null!, _empty = null!, _footer = null!, _notice = null!;
    private BridgeButton _switch = null!, _help = null!, _network = null!, _choose = null!, _open = null!,
        _copy = null!, _copyCode = null!, _showInFolder = null!;
    private BridgeStyle _theme;
    private NetworkChoice? _chosen;
    private string _destination;
    private string _pairingCode = "";
    private string _url = "";
    private TransferProgress? _progress;
    private int _uploads, _sessions, _received, _downloads;
    private bool _showQr = true;
    private bool QrVisible => Running && (_showQr || _sessions == 0);
    private bool HasTransfers => _uploads > 0 || _downloads > 0 || _server.PendingTransfers > 0;
    private bool _busy, _closing, _canClose, _arranging, _networkLost;
    private bool _keepSystemAwake;
    private int _lastDpi;
    private int U(int logical) => LogicalToDeviceUnits(logical);
    private bool Running => _server.IsRunning && _url.Length != 0;
    private bool Complete => _progress is { Saved: true } p && p.Index == p.Count;

    public Form1()
    {
        var saved = LoadSettings();
        _options = saved.Options ?? new();
        if (!Enum.IsDefined(_options.Layout)) _options = _options with { Layout = FolderLayout.Flat };
        if (_options.Stop is not ("manual" or "batch" or "idle10" or "idle30"))
            _options = _options with { Stop = "manual" };
        _theme = BridgeStyle.All.FirstOrDefault(t => t.Key == saved.Theme) ?? BridgeStyle.All[0];
        _destination = string.IsNullOrWhiteSpace(saved.ReceiveFolder) || !Path.IsPathFullyQualified(saved.ReceiveFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Product)
            : saved.ReceiveFolder;
        Text = Product;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        // Keep a full-resolution tile for the header, independent of the Shell's small icon.
        using (var tile = typeof(Form1).Assembly.GetManifestResourceStream("IPhoneBridge.Windows.icon-preview.png"))
        {
            using var logo = new Bitmap(tile!);
            _brand.Image = new Bitmap(logo);
        }
        var working = Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize = new Size(U(466), U(470));
        ClientSize = new Size(U(550), Math.Min(U(830), Math.Max(U(420), working.Height - U(90))));
        SuspendLayout();
        Controls.Add(_scroll);
        _scroll.Controls.Add(_page);
        BuildHeader();
        BuildReceiver();
        BuildFolderAndFiles();
        BuildSharing();
        BuildOptions();
        BuildTaskbar();
        ApplyStyle();
        SelectNetwork();
        UpdateState();
        _server.ConnectedDevicesChanged += count => OnUi(() =>
        {
            if (_sessions == 0 && count > 0) _showQr = false;
            _sessions = count;
            UpdateState();
        });
        _server.Shares.ActiveDownloadsChanged += count => OnUi(() =>
        {
            _downloads = count;
            if (count != 1 || _downloadProgress?.Saved == true)
            {
                _downloadProgress = null;
                _outgoingRate.Reset();
            }
            KeepAwake(_uploads > 0 || count > 0);
            UpdateState();
        });
        _server.PendingTransfersChanged += () => OnUi(() =>
        {
            if (_uploads == 0 && Running) UpdateActivity();
        });
        _server.ActiveUploadsChanged += count => OnUi(() =>
        {
            if (count > 0 && (Complete || _uploads > 1 || count > 1))
            {
                _progress = null;
                _incomingRate.Reset();
            }
            _uploads = count;
            KeepAwake(count > 0 || _downloads > 0);
            _batchTimer.Stop();
            if (count == 0 && !Complete) _batchTimer.Start();
            if (count != 0 || Complete) UpdateActivity();
        });
        _server.UploadProgress += progress => OnUi(() =>
        {
            if (!Running) return;
            _progress = progress;
            if (progress.Saved && progress.Index == progress.Count) QueueNotification(progress.Count, 0);
            if (_uploads <= 1) _incomingRate.Record(progress);
            UpdateProgress();
        });
        _server.FileReceived += file => OnUi(() => AddFile(file));
        _server.TransferFailed += message => OnUi(() =>
        {
            _progress = null;
            UpdateProgress();
            Notify(message, true);
        });
        _batchTimer.Tick += (_, _) =>
        {
            _batchTimer.Stop();
            if (_uploads == 0 && !Complete)
            {
                _progress = null;
                _incomingRate.Reset();
                UpdateActivity();
            }
        };
        _noticeTimer.Tick += (_, _) => { _noticeTimer.Stop(); ShowDefaultNotice(); };
        _networkTimer.Tick += (_, _) => { _networkTimer.Stop(); RefreshNetwork(); };
        _scroll.ClientSizeChanged += (_, _) => Arrange();
        DpiChanged += (_, _) => BeginInvoke(() => { ApplyStyle(); Arrange(); RenderQr(); });
        Resize += (_, _) => _tube.UpdateMotion();
        Shown += (_, _) =>
        {
            NetworkChange.NetworkAddressChanged += AddressChanged;
            ApplyStyle();
            Arrange();
            _switch.Focus();
            _tube.UpdateMotion();
        };
        ResumeLayout(true);
        Arrange();
    }

    private void OnUi(Action action)
    {
        if (!IsHandleCreated || IsDisposed || Disposing) return;
        try { BeginInvoke(() => { if (!_closing && !IsDisposed) action(); }); }
        catch (InvalidOperationException) when (Disposing || IsDisposed || !IsHandleCreated) { }
    }

    // The request belongs to the UI thread. Only prevent automatic system sleep during transfers.
    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private void KeepAwake(bool receiving)
    {
        const uint continuous = 0x80000000, systemRequired = 1;
        if (_keepSystemAwake == receiving) return;
        if (SetThreadExecutionState(receiving ? continuous | systemRequired : continuous) != 0)
            _keepSystemAwake = receiving;
    }

    private Label Caption(Control parent, string text, string role = "regular", ContentAlignment align = ContentAlignment.MiddleLeft)
    {
        var label = new Label { Text = text, Tag = role, AutoEllipsis = true, UseMnemonic = false, TextAlign = align };
        _labels.Add(label);
        parent.Controls.Add(label);
        return label;
    }

    private BridgeButton ActionButton(Control parent, string text, ActionStyle kind, EventHandler action)
    {
        var button = new BridgeButton { Text = text, Kind = kind, AccessibleName = text };
        button.Click += action;
        _buttons.Add(button);
        parent.Controls.Add(button);
        return button;
    }

    private void BuildHeader()
    {
        _page.Controls.Add(_brand);
        _title = Caption(_page, Product, "brand");
        _subtitle = Caption(_page, "同一個 Wi-Fi，手機和電腦雙向傳檔", "muted");
        _help = ActionButton(_page, "連線說明", ActionStyle.Plain, (_, _) => ShowHelp());
        _skin = Caption(_page, "介面", "strong");
        foreach (var style in BridgeStyle.All)
        {
            var button = ActionButton(_page, $"{_swatches.Count + 1:D2}", ActionStyle.Theme, (_, _) =>
            {
                if (_theme == style) return;
                _theme = style;
                ApplyStyle();
                _server.SetTheme(_theme.Key);
                SaveSettings();
            });
            button.Swatch = style;
            button.AccessibleName = style.Name;
            _tips.SetToolTip(button, style.Name);
            _swatches.Add(button);
        }
        _page.Controls.Add(_slot);
        _slot.Paint += (_, e) =>
        {
            using var pen = new Pen(_theme.Line) { DashStyle = DashStyle.Dash };
            e.Graphics.DrawRectangle(pen, 1, 1, Math.Max(0, _slot.Width - 3), Math.Max(0, _slot.Height - 3));
        };
        _status = Caption(_page, "", "status", ContentAlignment.MiddleCenter);
    }

    private void BuildReceiver()
    {
        _page.Controls.Add(_receiver);
        _receiver.Paint += DrawReceiver;
        _heading = Caption(_receiver, "接收檔案", "title");
        _detail = Caption(_receiver, "", "muted");
        _switch = ActionButton(_receiver, "啟動接收", ActionStyle.Switch, async (_, _) => await ToggleAsync());
        _switch.AccessibleName = "啟動接收";
        _receiver.Controls.Add(_tube);
        _tubeTitle = Caption(_receiver, "", "strong");
        _tubeDetail = Caption(_receiver, "", "muted");
        _percent = Caption(_receiver, "", "percent", ContentAlignment.MiddleRight);
        _receiver.Controls.Add(_qr);
        _qr.AccessibleName = "本次手機配對 QR Code";
        _qr.Cursor = Cursors.Hand;
        _qr.Click += (_, _) => EnlargeQr();
        _tips.SetToolTip(_qr, "按一下放大 QR Code");
        _manual = Caption(_receiver, "手動連線碼", "muted");
        _code = Caption(_receiver, "", "code");
        _address = Caption(_receiver, "", "address");
        _copy = ActionButton(_receiver, "複製網址", ActionStyle.Subtle, (_, _) => CopyText(_url, "網址已複製，請在手機瀏覽器開啟並輸入連線碼。"));
        _copyCode = ActionButton(_receiver, "複製碼", ActionStyle.Subtle, (_, _) => CopyText(_pairingCode, "已複製本次連線碼。"));
        _network = ActionButton(_receiver, "", ActionStyle.Subtle, (_, _) => OpenNetworkMenu());
        _network.AccessibleName = "選擇接收網路";
        _notice = Caption(_page, "", "muted", ContentAlignment.MiddleCenter);
    }

    private void BuildFolderAndFiles()
    {
        _page.Controls.Add(_folder);
        _folderTitle = Caption(_folder, "收件資料夾", "title");
        _path = Caption(_folder, _destination, "path");
        _path.Cursor = Cursors.Hand;
        _path.Click += (_, _) => OpenFolder();
        _choose = ActionButton(_folder, "變更", ActionStyle.Subtle, (_, _) => ChooseFolder());
        _open = ActionButton(_folder, "開啟資料夾", ActionStyle.Plain, (_, _) => OpenFolder());
        _page.Controls.Add(_history);
        _historyTitle = Caption(_history, "最近收到", "title");
        _showInFolder = ActionButton(_history, "顯示位置", ActionStyle.Plain, (_, _) => OpenSelected(true));
        _empty = Caption(_history, "收到的檔案會列在這裡", "muted", ContentAlignment.MiddleCenter);
        _history.Controls.Add(_files);
        _files.DrawItem += DrawFile;
        _files.DoubleClick += (_, _) => OpenSelected(false);
        _files.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; OpenSelected(e.Control); }
        };
        _files.SelectedIndexChanged += (_, _) => _showInFolder.Enabled = _files.SelectedIndex >= 0;
        _tips.SetToolTip(_files, "雙擊或按 Enter 開啟檔案，Ctrl + Enter 顯示位置");
        _footer = Caption(_page, $"BY floofyfox     ·     v{typeof(Form1).Assembly.GetName().Version?.ToString(3)}", "muted", ContentAlignment.MiddleCenter);
    }

    private void ApplyStyle()
    {
        var t = _theme;
        SuspendLayout();
        Font Face(float size, bool bold = false, bool mono = false)
        {
            // WinForms can keep the original Font when a new instance compares equal.
            // Hidden lists first create their handles on receipt, long after a theme change.
            var family = t.Pixel || mono ? "Consolas" : "Microsoft JhengHei UI";
            var cached = _fonts.FirstOrDefault(f => f.OriginalFontName == family && f.Size == size && f.Bold == bold);
            if (cached != null) return cached;
            var f = new Font(family, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            _fonts.Add(f);
            return f;
        }
        var regular = Face(10);
        var muted = Face(9.5f);
        var strong = Face(10.5f, true);
        var title = Face(13, true);
        var label = Face(10, true);
        var digits = Face(10.5f, true, true);
        BackColor = _page.BackColor = _scroll.BackColor = _slot.BackColor = _brand.BackColor = t.Page;
        foreach (var card in new[] { _receiver, _folder, _history, _sharing })
        {
            card.StyleSet = t;
            card.BackColor = t.Page;
            card.Invalidate();
        }
        foreach (var c in _labels)
        {
            c.BackColor = c.Parent == _page ? t.Page : t.Panel;
            c.ForeColor = c.Tag as string is "muted" or "address" or "path" ? t.Muted : t.Ink;
            c.Font = (c.Tag as string) switch
            {
                "title" => title,
                "brand" => Face(19, true),
                "code" => Face(18, true, true),
                "address" => Face(9f, false, true),
                "strong" => strong,
                "status" => label,
                "percent" => Face(17, true, true),
                "muted" => muted,
                _ => regular
            };
        }
        _tubeTitle.BackColor = _tubeDetail.BackColor = _percent.BackColor = _rate.BackColor = t.Tint;
        _devices?.ApplyTheme(t);
        _percent.ForeColor = t.Accent;
        _files.BackColor = t.Panel;
        _files.ForeColor = t.Ink;
        _files.Font = regular;
        _shared.BackColor = t.Panel;
        _shared.ForeColor = t.Ink;
        _shared.Font = regular;
        foreach (var b in _buttons)
        {
            b.StyleSet = t;
            b.BackColor = b.Parent == _page ? t.Page : t.Panel;
            b.Font = b.Kind == ActionStyle.Theme ? digits : label;
            if (b.Swatch is not null)
            {
                b.Active = b.Swatch == t;
                b.AccessibleDescription = b.Active ? "目前使用的介面" : "切換至" + b.Swatch.Name;
            }
            b.Invalidate();
        }
        _tips.SetToolTip(_skin, t.Name);
        _slot.Invalidate();
        ResumeLayout(true);
        UpdateState();
        Invalidate(true);
    }

    // All geometry is in 96-DPI logical units. QR and text never share a cell.
    private void Arrange()
    {
        if (_arranging || _footer is null || WindowState == FormWindowState.Minimized || _scroll.ClientSize.Width < 1) return;
        _arranging = true;
        try
        {
            _page.SuspendLayout();
            var dpi = DeviceDpi;
            int w = Math.Clamp((int)Math.Floor((_scroll.ClientSize.Width - U(32)) * 96d / dpi), 392, 590);
            int pad = w < 440 ? 14 : 20;
            int inner = w - pad * 2;
            void Place(Control c, int x, int y, int width, int height) =>
                c.SetBounds(U(x), U(y), U(width), U(height));
            Place(_brand, 2, 16, 46, 46);
            Place(_title, 59, 10, w - 157, 33);
            Place(_subtitle, 60, 43, w - 158, 23);
            Place(_optionsButton, w - 95, 8, 95, 34);
            Place(_help, w - 95, 43, 95, 28);
            Place(_skin, 3, 78, 42, 38);
            for (int i = 0; i < _swatches.Count; i++) Place(_swatches[i], 46 + i * 45, 75, 43, 43);
            Place(_slot, 231, 80, 33, 33);
            Place(_status, w - 111, 81, 110, 30);
            int qrSize = w < 444 ? 154 : 181;
            int top = 132;
            int qrTop = 169;
            int linkTop = QrVisible ? qrTop + qrSize + 10 : qrTop;
            int receiverHeight = linkTop + 56;
            Place(_receiver, 0, top, w, receiverHeight);
            Place(_heading, pad, 13, inner - 148, 31);
            Place(_detail, pad, 46, inner, 23);
            Place(_switch, w - pad - 139, 10, 139, 38);
            Place(_tube, pad + 4, 78, 74, 80);
            Place(_tubeTitle, pad + 85, _rate.Text.Length > 0 ? 80 : 87, inner - 168, 26);
            Place(_tubeDetail, pad + 85, _rate.Text.Length > 0 ? 105 : 116, inner - 96, 23);
            Place(_rate, pad + 85, 129, inner - 96, 24);
            Place(_percent, w - pad - 83, _rate.Text.Length > 0 ? 79 : 86, 72, 28);
            int x = pad + qrSize + (w < 444 ? 11 : 18);
            int right = w - pad - x;
            int line = qrTop + (qrSize - 144) / 2;
            Place(_qr, pad, qrTop, qrSize, qrSize);
            Place(_manual, x, line, right, 24);
            Place(_code, x, line + 24, right, 37);
            Place(_address, x, line + 61, right, 40);
            Place(_copy, x, line + 103, (right - 6) / 2 + 4, 37);
            Place(_copyCode, x + (right - 6) / 2 + 10, line + 103, right - (right - 6) / 2 - 10, 37);
            Place(_network, pad, linkTop, inner - (Running && _sessions > 0 ? 110 : 0), 37);
            Place(_qrToggle, w - pad - 102, linkTop, 102, 37);
            top += receiverHeight;
            Place(_notice, 2, top + 1, w - 4, 42);
            top += 45;
            int column = (w - 12) / 3;
            Place(_toPc, 0, top, column, 42);
            Place(_toPhone, column + 6, top, column, 42);
            Place(_deviceButton, 2 * column + 12, top, w - 2 * column - 12, 42);
            top += 52;
            var sectionTop = top;
            Place(_folder, 0, top, w, 96);
            Place(_folderTitle, pad, 9, inner - 185, 36);
            Place(_open, w - pad - 177, 10, 103, 35);
            Place(_choose, w - pad - 66, 10, 66, 35);
            Place(_path, pad, 51, inner, 30);
            _path.Text = CompactPath(_destination);
            top += 108;
            int free = (int)(_scroll.ClientSize.Height * 96d / dpi) - top - 48;
            int historyHeight = Math.Clamp(free, _received == 0 ? 104 : 120, 286);
            Place(_history, 0, top, w, historyHeight);
            Place(_historyTitle, pad, 10, inner - 108, 34);
            Place(_showInFolder, w - pad - 98, 10, 98, 34);
            Place(_empty, pad, 49, inner, historyHeight - 62);
            Place(_files, pad, 49, inner, historyHeight - 62);
            _files.ItemHeight = Math.Clamp(U(45), 28, 240);
            top += historyHeight;
            if (_sending)
            {
                int height = Math.Clamp((int)(_scroll.ClientSize.Height * 96d / dpi) - sectionTop - 48,
                    _shared.Items.Count > 0 ? 234 : 180, 350);
                Place(_sharing, 0, sectionTop, w, height);
                Place(_shareTitle, pad, 11, inner - 130, 38);
                Place(_pick, w - pad - 119, 12, 119, 38);
                Place(_shareHint, pad, 54, inner, 44);
                Place(_shareEmpty, pad, 100, inner, height - 116);
                Place(_shared, pad, 100, inner, height - 162);
                _shared.ItemHeight = Math.Clamp(U(42), 28, 240);
                Place(_shareFooter, pad, height - 53, inner - 201, 37);
                Place(_revoke, w - pad - 193, height - 53, 95, 37);
                Place(_clearShares, w - pad - 95, height - 53, 95, 37);
                top = sectionTop + height;
            }
            Place(_footer, 0, top + 3, w, 39);
            _page.Size = new Size(U(w), U(top + 48));
            _page.Location = new Point(Math.Max(0, (_scroll.ClientSize.Width - _page.Width) / 2), _scroll.AutoScrollPosition.Y);
            _page.ResumeLayout(true);
            _page.Invalidate(true);
            if (QrVisible && (_lastDpi != dpi || _qr.Tag as int? != qrSize))
            {
                _lastDpi = dpi;
                _qr.Tag = qrSize;
                RenderQr();
            }
        }
        finally { _arranging = false; }
    }

    private void DrawReceiver(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        int x = _tube.Left - U(4);
        BridgeStyle.PaintBox(g, new Rectangle(x, _tube.Top, _receiver.ClientSize.Width - x * 2, _tube.Height),
            _theme.Tint, _theme.Pixel ? 0 : U(12));
    }

    private void UpdateState()
    {
        var running = Running;
        var available = _chosen is not null;
        _switch.Active = running;
        _switch.Enabled = !_busy && (running || available);
        _switch.Text = _busy ? "處理中" : running ? "停止接收" : "啟動接收";
        _switch.AccessibleName = _switch.Text;
        _switch.Invalidate();
        _heading.Text = running ? QrVisible ? "掃碼連線" : "手機已配對" : "Wi-Fi 傳檔";
        _detail.Text = running ? QrVisible ? "手機相機掃碼，或開啟下方網址輸入連線碼。"
            : "需要配對其他裝置時，請按「顯示 QR」。"
            : "手機和電腦連上同一個 Wi-Fi，再開啟接收。";
        _status.BackColor = running ? _theme.GoodBg : _theme.Panel;
        _status.ForeColor = running ? _theme.Good : _theme.Muted;
        _network.Text = available ? $"{(_chosen!.Wireless ? "Wi-Fi" : "區域網路")}  ·  {_chosen.Address}{(running ? "" : "    切換網路")}" : "未找到私人網路，按一下重新搜尋";
        _network.AccessibleName = _network.Text;
        _network.Enabled = !_busy;
        _tips.SetToolTip(_network, available ? $"{_chosen!.Name}  ·  {_chosen.Address}" : "請連線到私人 Wi-Fi 或同一路由器的有線網路");
        _choose.Enabled = !_busy;
        _tips.SetToolTip(_choose, running ? "請先停止接收再變更資料夾" : "選擇收件資料夾");
        _open.Enabled = !_busy;
        _tips.SetToolTip(_path, _destination);
        foreach (var c in new Control[] { _qr, _code, _manual, _address, _copy, _copyCode }) c.Visible = QrVisible;
        _qrToggle.Visible = running && _sessions > 0;
        _qrToggle.Text = _qrToggle.AccessibleName = QrVisible ? "收合 QR" : "顯示 QR";
        _manual.Text = "手動連線碼";
        _code.Text = running ? _pairingCode.Insert(4, " ") : "";
        _address.Text = _url.TrimEnd('/');
        _tips.SetToolTip(_address, _url);
        _empty.Visible = _received == 0;
        _files.Visible = _showInFolder.Visible = _received > 0;
        _showInFolder.Enabled = _files.SelectedIndex >= 0;
        _historyTitle.Text = _received == 0 ? "最近收到" : $"最近收到   ·   {_received}";
        UpdateSharing();
        UpdateDevicesButton();
        UpdateActivity();
        if (!_noticeTimer.Enabled) ShowDefaultNotice();
        Arrange();
    }

    private void UpdateActivity()
    {
        _status.Text = _busy ? "處理中" : !Running ? _chosen is not null ? "尚未啟動" : "等待網路"
            : _uploads > 0 || _downloads > 0 ? "傳輸中" : _sessions > 0 ? $"已配對 {_sessions}" : "等待掃碼";
        UpdateProgress();
    }

    private string CompactPath(string path)
    {
        if (_path.Width < U(110) || TextRenderer.MeasureText(path, _path.Font).Width <= _path.Width) return path;
        var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return Path.GetPathRoot(path) + "…\\" + folder;
    }

    private void UpdateProgress()
    {
        var running = Running;
        var progress = _progress;
        bool concurrent = _uploads > 1;
        string rate = "";
        int? percent = null;
        if (!running)
        {
            _tubeTitle.Text = _chosen is null ? "尚未連上網路" : "準備接收";
            _tubeDetail.Text = _chosen is null ? "連上 Wi-Fi 後再重新搜尋" : "開啟接收即可顯示 QR Code";
        }
        else if (concurrent)
        {
            _tubeTitle.Text = $"正在接收 {_uploads} 個檔案";
            _tubeDetail.Text = "各手機會分別顯示傳送進度";
        }
        else if (_downloads > 0 && _uploads == 0)
        {
            _tubeTitle.Text = "手機正在下載";
            _tubeDetail.Text = $"正在提供 {_downloads} 個下載，請保持連線";
            if (_downloads == 1 && _downloadProgress is { Total: > 0 } download)
            {
                percent = (int)Math.Clamp(100d * download.Received / download.Total.Value, 0, 100);
                _tubeDetail.Text = download.Name;
                rate = _outgoingRate.Describe();
            }
        }
        else if (progress is null || (_sending && _uploads == 0))
        {
            var pending = _server.PendingTransfers;
            _tubeTitle.Text = _uploads > 0 ? "準備寫入" : _sessions == 0 ? "等待手機掃碼"
                : _sending ? _shared.Items.Count > 0 ? "等待手機下載" : "選擇分享檔案"
                : pending > 0 ? $"可續傳 {pending} 個檔案" : "已配對，等待傳送";
            _tubeDetail.Text = _sessions == 0 ? "iPhone、Android 皆可用相機掃碼"
                : _sending ? "在手機按「從電腦接收」"
                : pending > 0 ? "請在手機原分頁繼續傳送" : "在手機選擇檔案，或直接拍照傳送";
        }
        else
        {
            percent = Complete ? 100 : progress.Total is > 0 ? (int)Math.Clamp(100d * progress.Received / progress.Total.Value, 0, 99)
                : (progress.Index - (progress.Saved ? 0 : 1)) * 100 / progress.Count;
            _tubeTitle.Text = Complete ? $"已收齊 {progress.Count} 個檔案" : progress.Saved
                ? $"已收到 {progress.Index} / {progress.Count}" : $"正在接收 {progress.Index} / {progress.Count}";
            _tubeDetail.Text = progress.Name;
            if (!Complete) rate = _incomingRate.Describe();
        }
        _rate.Text = rate;
        _rate.Visible = rate.Length > 0;
        _tubeTitle.Top = U(rate.Length > 0 ? 80 : 87);
        _tubeDetail.Top = U(rate.Length > 0 ? 105 : 116);
        _percent.Top = U(rate.Length > 0 ? 79 : 86);
        _percent.Text = percent.HasValue ? $"{percent}%" : "";
        SetTaskbar(percent);
        _tube.Display(_theme, running, percent, (_uploads > 0 && !concurrent && !Complete) || (_downloads > 0 && _uploads == 0));
        _tips.SetToolTip(_tubeDetail, _tubeDetail.Text);
        _tips.SetToolTip(_status, _sessions > 0 ? "已配對的工作階段數，關閉手機頁面後可能仍會計入。停止接收可清除所有配對。" : _status.Text);
    }

    private void ShowDefaultNotice()
    {
        _notice.ForeColor = _theme.Muted;
        _notice.Text = _networkLost ? "原本的網路已中斷。確認網路後，請重新啟動接收。"
            : SettingsSummary();
    }

    private void Notify(string text, bool error = false)
    {
        _noticeTimer.Stop();
        _notice.Text = text;
        _notice.ForeColor = error ? _theme.Key switch
        {
            "studio" => Color.LightSalmon, "gba" => Color.FromArgb(82, 35, 17), _ => Color.FromArgb(165, 46, 52)
        } : _theme.Accent;
        _noticeTimer.Start();
    }

    private void CopyText(string text, string confirmation)
    {
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); Notify(confirmation); }
        catch (System.Runtime.InteropServices.ExternalException) { Notify("暫時無法使用剪貼簿，請稍後再試。", true); }
    }

    private void ShowHelp()
    {
        MessageBox.Show(this,
            "1. 手機和電腦連到同一個私人 Wi-Fi，電腦也能用網路線接到同一路由器。\n\n" +
            "2. 確認收件資料夾，開啟接收。用手機相機掃碼即可配對，也可以點 QR Code 放大。\n\n" +
            "3. 手機選檔傳送或直接拍照。大檔中斷後，可在 30 分鐘內回到原分頁繼續，請保持電腦端接收開啟。\n\n" +
            "4. 電腦按「傳到手機」後選檔或拖入檔案。在手機按「從電腦接收」下載。本次配對的所有手機都能下載分享中的檔案。\n\n" +
            "5. 在「裝置與訊息」選擇手機，傳送文字、網址或解除該台配對。停止接收時，所有對話和配對都會清除。\n\n" +
            "「傳輸設定」可以調整收件分類、自動停收及加密方式。預設 HTTP 未加密，請限用可信任的私人網路。HTTPS 需手機信任的伺服器憑證。\n\n" +
            "掃碼後無法連線？\n請避開訪客網路。若有多張網卡，可停止接收後切換網路。防火牆僅允許私人網路。請勿外流 QR Code 或連線碼。",
            "如何用 Wi-Fi 傳檔", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void AddressChanged(object? sender, EventArgs e) => OnUi(() =>
    {
        _networkTimer.Stop();
        _networkTimer.Start();
    });

    private void RefreshNetwork()
    {
        if (_busy) { _networkTimer.Start(); return; }
        if (_closing) return;
        var choices = GetNetworks();
        if (Running)
        {
            if (!choices.Any(c => c == _chosen)) _ = StopAfterNetworkLossAsync();
            return;
        }
        SelectNetwork(choices);
        UpdateState();
    }

    private async Task StopAfterNetworkLossAsync()
    {
        _networkLost = true;
        _noticeTimer.Stop();
        await ToggleAsync(networkLost: true);
    }

    private void SelectNetwork(List<NetworkChoice>? choices = null)
    {
        choices ??= GetNetworks();
        _chosen = choices.FirstOrDefault(c => c == _chosen) ?? choices.FirstOrDefault();
    }

    private void OpenNetworkMenu()
    {
        if (Running)
        {
            Notify("如要切換網路，請先停止接收，切換後再掃描新的 QR Code。");
            return;
        }
        var choices = GetNetworks();
        SelectNetwork(choices);
        UpdateState();
        if (choices.Count == 0) { Notify("找不到私人網路，請確認已連到 Wi-Fi 或有線網路。", true); return; }
        while (_networkMenu.Items.Count > 0) _networkMenu.Items[0].Dispose();
        foreach (var choice in choices)
        {
            var option = new ToolStripMenuItem($"{choice.Name.Replace("&", "&&")}    {choice.Address}") { Checked = choice == _chosen };
            option.Click += (_, _) =>
            {
                _chosen = choice;
                _networkLost = false;
                UpdateState();
            };
            _networkMenu.Items.Add(option);
        }
        _networkMenu.Show(_network, new Point(0, _network.Height));
    }

    private static List<NetworkChoice> GetNetworks()
    {
        var choices = new List<NetworkChoice>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                try
                {
                    var properties = nic.GetIPProperties();
                    var wireless = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                    var gateway = properties.GatewayAddresses.Any(a =>
                        a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.Equals(IPAddress.Any));
                    foreach (var unicast in properties.UnicastAddresses)
                    {
                        var ip = unicast.Address;
                        if (ip.AddressFamily != AddressFamily.InterNetwork) continue;
                        var b = ip.GetAddressBytes();
                        if (b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168)
                            choices.Add(new(nic.Id, nic.Name, ip, wireless, gateway));
                    }
                }
                catch (NetworkInformationException) { /* A transient adapter disappeared. */ }
            }
        }
        catch (NetworkInformationException) { }
        return choices.OrderByDescending(n => n.Wireless).ThenByDescending(n => n.Gateway)
            .DistinctBy(n => n.Address).ToList();
    }

    private async Task ToggleAsync(bool networkLost = false)
    {
        if (_busy || _closing) return;
        if (_autoStopping)
        {
            if (!Running || HasTransfers || !_server.TryBeginAutoStop(_options.Stop == "batch", IdleLimit())) return;
        }
        else if (!networkLost && HasTransfers && !ConfirmStop()) return;
        _busy = true;
        _noticeTimer.Stop();
        UpdateState();
        try
        {
            if (_server.IsRunning)
            {
                ClearSession();
                await _server.StopAsync();
                _tls?.Dispose();
                _tls = null;
                RefreshSharedFiles();
                SelectNetwork();
                if (!networkLost) Notify(_autoStopping ? "已依設定自動停收，所有配對都已失效。" : "已停止接收，所有配對都已失效。");
            }
            else if (!networkLost)
            {
                var previous = _chosen;
                SelectNetwork();
                if (_chosen is null || _chosen != previous)
                {
                    Notify("網路已變更，請確認網路後再開啟接收。", true);
                    return;
                }
                _networkLost = false;
                if (!EnsureCertificate()) return;
                _pairingCode = RandomNumberGenerator.GetInt32(100_000_000).ToString("D8");
                var urls = await _server.StartAsync(_destination, _pairingCode, [_chosen.Address], _theme.Key, _options.Layout, _tls);
                _url = urls.Single();
                _serviceTimer.Start();
                RenderQr();
                _scroll.AutoScrollPosition = Point.Empty;
            }
        }
        catch (Exception ex)
        {
            ClearSession();
            try { await _server.StopAsync(); } catch (Exception) { /* Report the original error. */ }
            _tls?.Dispose();
            _tls = null;
            var advice = ex is UnauthorizedAccessException or DirectoryNotFoundException
                ? "請確認收件資料夾與憑證檔案的權限。" : _options.Encrypted ? "無法啟用 HTTPS，請確認憑證、主機名稱與網路設定。"
                : "請確認 Wi-Fi、收件資料夾與私人網路防火牆設定。";
            MessageBox.Show(this, advice + "\n\n" + ex.Message, "無法切換接收狀態", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _busy = false;
            UpdateState();
            if (_closing) BeginInvoke(CloseAfterStop);
        }
    }

    private bool ConfirmStop() => MessageBox.Show(this,
        "仍有傳輸中或等待續傳的檔案。停止會中斷傳輸、清除未完成的暫存並撤回所有分享。已收到的檔案會保留。確定停止嗎？",
        Product, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void ClearSession()
    {
        _serviceTimer.Stop();
        _devices?.Close();
        _hasNewText = false;
        _incomingRate.Reset();
        _outgoingRate.Reset();
        _downloadProgress = null;
        KeepAwake(false);
        _pairingCode = _url = "";
        _uploads = _downloads = _sessions = 0;
        _showQr = true;
        _progress = null;
        _batchTimer.Stop();
        var old = _qr.Image;
        _qr.Image = null;
        old?.Dispose();
        _qr.Visible = false;
    }

    private Bitmap MakeQr(int area)
    {
        using var data = QRCodeGenerator.GenerateQrCode(_url + "#code=" + _pairingCode, QRCodeGenerator.ECCLevel.Q);
        using var code = new QRCode(data);
        return code.GetGraphic(Math.Max(1, area / data.ModuleMatrix.Count), Color.Black, Color.White, drawQuietZones: true);
    }

    private void RenderQr()
    {
        if (!Running) return;
        var old = _qr.Image;
        _qr.Image = MakeQr(Math.Min(_qr.Width, _qr.Height));
        old?.Dispose();
    }

    private void EnlargeQr()
    {
        if (!Running) return;
        int side = Math.Min(U(450), Math.Min(Screen.FromControl(this).WorkingArea.Height - U(105),
            Screen.FromControl(this).WorkingArea.Width - U(50)));
        using var image = MakeQr(side);
        using var dialog = new Form
        {
            Text = "用手機相機掃描以配對", ClientSize = new Size(side, side), Icon = Icon,
            BackColor = Color.White, StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            KeyPreview = true, BackgroundImage = image, BackgroundImageLayout = ImageLayout.Center
        };
        dialog.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) dialog.Close(); };
        dialog.Click += (_, _) => dialog.Close();
        _switch.EnabledChanged += OnSwitchChanged;
        try { dialog.ShowDialog(this); }
        finally { _switch.EnabledChanged -= OnSwitchChanged; }
        void OnSwitchChanged(object? sender, EventArgs e) { if (!_switch.Enabled) dialog.Close(); }
    }

    private void ChooseFolder()
    {
        if (Running)
        {
            Notify("請先停止接收，再變更收件資料夾。已收到的檔案會保留在原處。");
            return;
        }
        using var dialog = new FolderBrowserDialog { Description = "選擇收件資料夾", UseDescriptionForTitle = true };
        if (Directory.Exists(_destination)) dialog.SelectedPath = _destination;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _destination = dialog.SelectedPath;
        SaveSettings();
        UpdateState();
    }

    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(_destination);
            var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            info.ArgumentList.Add(_destination);
            Process.Start(info);
        }
        catch (Exception ex) { Notify("開啟資料夾失敗，請確認位置和權限。", true); _tips.SetToolTip(_path, ex.Message); }
    }

    private void AddFile(ReceivedFile file)
    {
        _received++;
        _files.BeginUpdate();
        _files.Items.Insert(0, file);
        if (_files.Items.Count > 100) _files.Items.RemoveAt(100);
        if (_files.SelectedIndex < 1) _files.SelectedIndex = 0;
        _files.TopIndex = 0;
        _files.EndUpdate();
        UpdateState();
    }

    private void DrawFile(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || _files.Items[e.Index] is not ReceivedFile file) return;
        var selected = (e.State & DrawItemState.Selected) != 0;
        var g = e.Graphics;
        var t = _theme;
        var r = e.Bounds;
        using var bg = new SolidBrush(selected ? t.Tint : t.Panel);
        g.FillRectangle(bg, r);
        g.SmoothingMode = _theme.Pixel ? SmoothingMode.None : SmoothingMode.AntiAlias;
        var ext = Path.GetExtension(file.Name).TrimStart('.').ToUpperInvariant();
        if (ext.Length is 0 or > 4 || !ext.All(char.IsAsciiLetterOrDigit)) ext = "FILE";
        var glyph = new Rectangle(r.Left + U(4), r.Top + U(5), U(44), U(34));
        BridgeStyle.PaintBox(g, glyph, selected ? t.Panel : t.Tint, t.Pixel ? 0 : U(8));
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(g, ext, _subtitle.Font, glyph, t.Accent, flags | TextFormatFlags.HorizontalCenter);
        var name = new Rectangle(glyph.Right + U(10), r.Y, r.Width - U(130), r.Height);
        TextRenderer.DrawText(g, file.Name, _files.Font, name, t.Ink, flags);
        TextRenderer.DrawText(g, $"{file.Time:HH:mm}", _subtitle.Font,
            new Rectangle(r.Right - U(76), r.Top + U(2), U(70), U(20)), t.Muted, flags | TextFormatFlags.Right);
        TextRenderer.DrawText(g, file.SizeDescription, _subtitle.Font,
            new Rectangle(r.Right - U(76), r.Top + U(22), U(70), U(20)), t.Muted, flags | TextFormatFlags.Right);
        e.DrawFocusRectangle();
    }

    private void OpenSelected(bool locate)
    {
        if (_files.SelectedItem is not ReceivedFile { FilePath: { } path }) return;
        if (!File.Exists(path)) { Notify("找不到這個檔案，可能已移動或更名。", true); return; }
        try
        {
            // Only open common media and documents directly. Other types are selected in Explorer.
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (locate || ext is not (".jpg" or ".jpeg" or ".png" or ".heic" or ".heif" or ".webp" or ".gif" or ".avif" or
                ".mp4" or ".mov" or ".m4v" or ".mkv" or ".webm" or ".wav" or ".mp3" or ".m4a" or ".pdf" or ".txt"))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception) { Notify("無法開啟檔案，請改用「顯示位置」。", true); }
    }

    private static UserSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath) && JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(SettingsPath)) is { } saved)
                return saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new(null, null);
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var temporary = SettingsPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new UserSettings(_destination, _theme.Key, _options)));
            File.Move(temporary, SettingsPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify("無法儲存偏好，下次開啟可能要重新選擇。", true);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_canClose || e.Cancel) return;
        if (!_busy && !_server.IsRunning) return;
        e.Cancel = true;
        if (_closing || (HasTransfers && e.CloseReason == CloseReason.UserClosing && !ConfirmStop())) return;
        _closing = true;
        Enabled = false;
        if (!_busy) BeginInvoke(CloseAfterStop);
    }

    private async void CloseAfterStop()
    {
        try { await _server.StopAsync(); }
        catch (Exception ex) { Debug.WriteLine(ex.Message); }
        _canClose = true;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            KeepAwake(false);
            NetworkChange.NetworkAddressChanged -= AddressChanged;
            _batchTimer.Dispose();
            _networkTimer.Dispose();
            _serviceTimer.Dispose();
            DisposeTaskbar();
            _tls?.Dispose();
            _noticeTimer.Dispose();
            _networkMenu.Dispose();
            _tips.Dispose();
            _brand.Image?.Dispose();
            _qr.Image?.Dispose();
            foreach (var f in _fonts) f.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed record NetworkChoice(string Id, string Name, IPAddress Address, bool Wireless, bool Gateway);
    private sealed record UserSettings(string? ReceiveFolder, string? Theme, TransferOptions? Options = null);
}
