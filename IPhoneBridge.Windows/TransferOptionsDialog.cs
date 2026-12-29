using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace IPhoneBridge.Windows;

internal sealed record TransferOptions(FolderLayout Layout = FolderLayout.Flat, string Stop = "manual",
    string Security = "http", string Host = "", string CertFile = "", string Thumbprint = "", bool Notifications = true)
{
    internal string FolderDescription => Layout switch
    {
        FolderLayout.Date => "收件日期",
        FolderLayout.Type => "檔案類型",
        FolderLayout.DateThenType => "日期與類型",
        _ => "不分類"
    };
    internal string StopDescription => Stop switch
    {
        "batch" => "收齊後 15 秒停收",
        "idle10" => "閒置 10 分鐘停收",
        "idle30" => "閒置 30 分鐘停收",
        _ => "手動停收"
    };
    internal bool Encrypted => Security != "http";
    internal BridgeTls? CreateTls(string password) => Security switch
    {
        "http" => null,
        "pfx" => BridgeTls.LoadFile(Host, CertFile, password),
        "store" => BridgeTls.LoadFromStore(Host, Thumbprint),
        _ => throw new InvalidOperationException("請重新選擇連線方式。")
    };
}

internal sealed class TransferOptionsDialog : Form
{
    private readonly ComboBox _layout, _stop, _mode, _store;
    private readonly TextBox _host, _file, _password;
    private readonly Label _example, _guidance, _sourceTitle, _passTitle, _hostTitle;
    private readonly BridgeButton _browse;
    private readonly CheckBox _notifications;
    private readonly IPAddress? _address;
    private readonly TransferOptions _initial;
    private readonly bool _running;
    private readonly Panel _body;
    private readonly List<string> _thumbprints = [];
    private bool _loaded;
    internal TransferOptions Options { get; private set; }
    internal BridgeTls? SelectedTls { get; private set; }

    public TransferOptionsDialog(BridgeStyle theme, TransferOptions options, IPAddress? address, bool running)
    {
        _initial = Options = options;
        _running = running;
        _address = address;
        Text = "傳輸設定";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font(theme.Pixel ? "Consolas" : "Microsoft JhengHei UI", 10);
        ForeColor = theme.Ink;
        BackColor = theme.Page;
        ClientSize = new Size(462, 638);
        MinimumSize = new Size(430, 360);
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        var bar = new Panel { Dock = DockStyle.Bottom, Height = 99, BackColor = theme.Panel };
        _body = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        Controls.Add(_body);
        Controls.Add(bar);
        Label LabelAt(string value, int y, int height = 26, bool heading = true)
        {
            var caption = new Label
            {
                Text = value, Bounds = new Rectangle(22, y, 396, height), UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = heading ? theme.Ink : theme.Muted,
                Font = new Font(Font.FontFamily, heading ? 10.5f : 9.25f, heading ? FontStyle.Bold : FontStyle.Regular)
            };
            _body.Controls.Add(caption);
            return caption;
        }
        ComboBox Choices(int y, string name, params string[] labels)
        {
            var combo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, BackColor = theme.Panel, ForeColor = theme.Ink,
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Font.Height + 5,
                Bounds = new Rectangle(22, y, 395, 32), AccessibleName = name, FlatStyle = FlatStyle.Flat
            };
            combo.DrawItem += (_, e) =>
            {
                bool highlight = (e.State & (DrawItemState.Selected | DrawItemState.ComboBoxEdit)) == DrawItemState.Selected;
                using var fill = new SolidBrush(highlight ? theme.Accent : theme.Panel);
                e.Graphics.FillRectangle(fill, e.Bounds);
                if (e.Index < 0 || e.Index >= combo.Items.Count) return;
                TextRenderer.DrawText(e.Graphics, combo.GetItemText(combo.Items[e.Index]), combo.Font, e.Bounds,
                    !combo.Enabled ? theme.Muted : highlight ? theme.OnAccent : theme.Ink,
                    TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                e.DrawFocusRectangle();
            };
            combo.Items.AddRange(labels);
            if (labels.Length > 0) combo.SelectedIndex = 0;
            _body.Controls.Add(combo);
            return combo;
        }
        TextBox Field(int y, string name, int width = 395)
        {
            var box = new TextBox
            {
                AccessibleName = name, BackColor = theme.Panel, ForeColor = theme.Ink,
                Bounds = new Rectangle(22, y, width, 29), BorderStyle = BorderStyle.FixedSingle
            };
            _body.Controls.Add(box);
            return box;
        }
        BridgeButton ButtonAt(Control parent, string text, int x, int y, int width, bool primary = false)
        {
            var b = new BridgeButton
            {
                Text = text, AccessibleName = text, Kind = primary ? ActionStyle.Primary : ActionStyle.Subtle,
                StyleSet = theme, BackColor = parent.BackColor, Bounds = new Rectangle(x, y, width, 38)
            };
            parent.Controls.Add(b);
            return b;
        }
        LabelAt("收件分類", 13);
        _layout = Choices(43, "收件分類", "不分類，直接存入收件資料夾", "依收件日期", "依檔案類型", "先依日期，再依類型");
        _layout.SelectedIndex = (int)options.Layout;
        _example = LabelAt("", 71, 28, false);
        _layout.SelectedIndexChanged += (_, _) => UpdateExample();
        UpdateExample();
        LabelAt("自動停止接收", 106);
        _stop = Choices(136, "自動停止接收", "手動停收", "一批傳輸完成後 15 秒", "閒置 10 分鐘", "閒置 30 分鐘");
        _stop.SelectedIndex = options.Stop switch { "batch" => 1, "idle10" => 2, "idle30" => 3, _ => 0 };
        LabelAt("傳輸中或有待續傳的檔案時會暫停倒數。停止後，分享、配對和本次訊息都會清除。", 166, 43, false);
        LabelAt("連線方式", 218);
        _mode = Choices(249, "連線方式", "HTTP  ·  僅限可信任的私人網路", "HTTPS  ·  Windows 個人憑證", "HTTPS  ·  PFX 或 P12 憑證檔");
        _mode.SelectedIndex = options.Security switch { "http" => 0, "store" => 1, "pfx" => 2, _ => -1 };
        _guidance = LabelAt("", 280, 64, false);
        _hostTitle = LabelAt("憑證對應的主機名稱或 IPv4", 351);
        _host = Field(379, "主機名稱或 IPv4");
        _host.Text = string.IsNullOrEmpty(options.Host) ? address?.ToString() ?? "" : options.Host;
        _sourceTitle = LabelAt("伺服器憑證", 414);
        _store = Choices(444, "Windows 個人憑證");
        _file = Field(444, "憑證路徑", 304);
        _file.ReadOnly = true;
        _file.Text = options.CertFile;
        _browse = ButtonAt(_body, "選取", 330, 437, 87);
        _passTitle = LabelAt("憑證密碼（僅本次使用）", 478);
        _password = Field(507, "憑證密碼");
        _password.UseSystemPasswordChar = true;
        _browse.Click += (_, _) =>
        {
            using var picker = new OpenFileDialog
            {
                Title = "選取自己的 HTTPS 憑證", Filter = "伺服器憑證|*.pfx;*.p12",
                CheckFileExists = true, RestoreDirectory = true
            };
            if (picker.ShowDialog(this) == DialogResult.OK) { _file.Text = picker.FileName; _password.Clear(); }
        };
        _layout.Enabled = _mode.Enabled = _host.Enabled = _store.Enabled = _browse.Enabled = _password.Enabled = !running;
        _mode.SelectedIndexChanged += (_, _) => UpdateSecurity();
        UpdateSecurity();
        _notifications = new CheckBox
        {
            Checked = options.Notifications, ForeColor = theme.Ink, BackColor = theme.Panel,
            Text = "傳輸完成時顯示 Windows 通知", Bounds = new Rectangle(23, 6, 394, 34)
        };
        bar.Controls.Add(_notifications);
        var cancel = ButtonAt(bar, "取消", 22, 46, 103);
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        var save = ButtonAt(bar, "儲存設定", 262, 46, 155, true);
        save.Click += (_, _) => SaveOptions();
        AcceptButton = save;
        Shown += (_, _) =>
        {
            var screen = Screen.FromControl(this).WorkingArea;
            if (Height > screen.Height) { Height = screen.Height - 10; CenterToParent(); }
            if (options.Security == "pfx" && !running) _password.Focus();
        };
    }

    private void UpdateExample()
    {
        string date = DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        string path = ((FolderLayout)_layout.SelectedIndex) switch
        {
            FolderLayout.Date => date + " ＼ ",
            FolderLayout.Type => "照片 ＼ ",
            FolderLayout.DateThenType => date + " ＼ 照片 ＼ ",
            _ => ""
        };
        _example.Text = "範例   收件資料夾 ＼ " + path + "IMG_0108.jpg";
    }

    private void UpdateSecurity()
    {
        bool pfx = _mode.SelectedIndex == 2, store = _mode.SelectedIndex == 1;
        _guidance.Text = _running ? "接收中可調整自動停收。請先停止接收，再變更收件分類或連線方式。"
            : pfx || store ? "手機須信任此憑證，且主機名稱須指向所選電腦 IP。請勿略過瀏覽器警告。僅使用自己管理的伺服器憑證。"
            : "HTTP 不會加密檔案、訊息或配對碼。若有合適的伺服器憑證，可選擇 HTTPS，掃碼時全程使用加密連線。";
        _host.Visible = _hostTitle.Visible = _sourceTitle.Visible = pfx || store;
        _store.Visible = store;
        _file.Visible = _browse.Visible = _passTitle.Visible = _password.Visible = pfx;
        _sourceTitle.Text = store ? "目前 Windows 使用者的個人憑證" : "本機 PFX 或 P12 檔案";
        if (!store || _loaded) return;
        try
        {
            using var certificates = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            certificates.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            foreach (var certificate in certificates.Certificates)
            {
                using (certificate)
                {
                    if (!certificate.HasPrivateKey) continue;
                    var name = certificate.GetNameInfo(X509NameType.SimpleName, false);
                    _store.Items.Add($"{name}  ·  {certificate.NotAfter:yyyy-MM-dd}  ·  {certificate.Thumbprint[^8..]}");
                    _thumbprints.Add(certificate.Thumbprint);
                }
            }
            _loaded = true;
        }
        catch (CryptographicException) { _guidance.Text = "無法讀取 Windows 個人憑證，請確認權限或選用 PFX 憑證檔。"; }
        _store.SelectedIndex = _thumbprints.IndexOf(_initial.Thumbprint);
        if (_thumbprints.Count == 0) _sourceTitle.Text = "找不到含私密金鑰的個人憑證";
    }

    private void SaveOptions()
    {
        var stop = _stop.SelectedIndex switch { 1 => "batch", 2 => "idle10", 3 => "idle30", _ => "manual" };
        if (_running) Options = _initial with { Stop = stop };
        else
        {
            if (_mode.SelectedIndex < 0 || _layout.SelectedIndex < 0) return;
            var security = _mode.SelectedIndex switch { 1 => "store", 2 => "pfx", _ => "http" };
            var thumb = _store.SelectedIndex >= 0 ? _thumbprints[_store.SelectedIndex] : "";
            Options = new TransferOptions((FolderLayout)_layout.SelectedIndex, stop, security,
                security == "http" ? "" : _host.Text.Trim(), security == "pfx" ? _file.Text : "", security == "store" ? thumb : "");
            try
            {
                SelectedTls = Options.CreateTls(_password.Text);
                SelectedTls?.Validate(_address);
            }
            catch (Exception ex) when (ex is CryptographicException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                SelectedTls?.Dispose();
                SelectedTls = null;
                MessageBox.Show(this, ex is InvalidOperationException ? ex.Message : "無法讀取憑證，請檢查檔案、密碼及私密金鑰。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }
        Options = Options with { Notifications = _notifications.Checked };
        _password.Clear();
        DialogResult = DialogResult.OK;
    }
}
