using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace IPhoneBridge.Setup;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var guard = new Mutex(true, @"Local\floofyfox.IPhoneBridge.Setup", out var first);
        if (!first)
        {
            MessageBox.Show("安裝程式已開啟，請回到原本的視窗。", "iPhone Bridge");
            return;
        }
        Application.Run(new SetupForm());
    }
}

internal sealed class SetupForm : Form
{
#if LIGHT
    private static readonly bool Light = true;
#else
    private static readonly bool Light = false;
#endif
    private static readonly Color Ink = Color.FromArgb(24, 42, 72);
    private static readonly Color Muted = Color.FromArgb(81, 99, 128);
    private static readonly Color Blue = Color.FromArgb(40, 93, 234);
    private static readonly Color Soft = Color.FromArgb(239, 244, 255);
    private static readonly Color Green = Color.FromArgb(16, 116, 83);
    private readonly Label _status;
    private readonly Label _detail;
    private readonly Button _primary;
    private readonly Button _close;
    private readonly Button _download;
    private readonly Button _recheck;
    private readonly ProgressBar _progress = new();
    private bool _installing;
    private bool _complete;

    public SetupForm()
    {
        SuspendLayout();
        Text = "iPhone Bridge 安裝程式";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.White;
        Font = new Font("Microsoft JhengHei UI", 10F);
        ClientSize = new Size(528, Light ? 486 : 438);

        using var image = Installation.Payload("phone-bridge.ico");
        using var mark = new Icon(image, 64, 64);
        var logo = new PictureBox
        {
            Image = mark.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom,
            Bounds = new Rectangle(26, 27, 60, 60), TabStop = false
        };
        Controls.Add(logo);
        Mark("iPhone Bridge", 100, 22, 275, 40, 21, Ink, true);
        Mark("與 iPhone 或 Android 雙向傳送照片、影片與檔案", 102, 60, 396, 25, 10, Muted);
        var badge = Mark(Light ? "輕量版" : "完整版", 412, 27, 86, 28, 10, Blue, true);
        badge.BackColor = Soft;
        badge.TextAlign = ContentAlignment.MiddleCenter;

        var card = new Panel { Bounds = new Rectangle(30, 108, 468, Light ? 150 : 102), BackColor = Soft };
        Controls.Add(card);
        _status = Mark("已包含執行環境", 18, 10, 432, 27, 11, Ink, true, card);
        _detail = Mark("可直接安裝，不必另外下載 .NET 10。\n程式只會安裝到目前使用的 Windows 帳號。", 18, 38, 432, 54, 10, Muted, false, card);
        _download = ActionButton("前往微軟下載 .NET 10", 18, 98, 207, 36, false, card);
        _recheck = ActionButton("重新檢查", 235, 98, 106, 36, false, card);
        _download.Visible = _recheck.Visible = Light;
        _download.Click += (_, _) => Open("https://dotnet.microsoft.com/zh-tw/download/dotnet/10.0");
        _recheck.Click += (_, _) => RefreshRuntime();

        int y = card.Bottom + 16;
        Mark("安裝位置", 30, y, 440, 25, 10, Ink, true);
        Controls.Add(new TextBox
        {
            ReadOnly = true, Text = Installation.Folder, BackColor = Color.White, ForeColor = Muted,
            BorderStyle = BorderStyle.None, Bounds = new Rectangle(30, y + 31, 468, 28),
            AccessibleName = "安裝位置", TabStop = false
        });
        _progress.Bounds = new Rectangle(30, y + 63, 468, 6);
        _progress.Visible = false;
        Controls.Add(_progress);
        _primary = ActionButton(File.Exists(Installation.AppPath) ? "更新或重新安裝" : "立即安裝", 30, y + 83, 331, 46, true);
        _close = ActionButton("取消", 373, y + 83, 125, 46, false);
        _primary.Click += InstallClicked;
        _close.Click += (_, _) => Close();
        AcceptButton = _primary;
        CancelButton = _close;
        Mark("Windows x64   ·   v" + Installation.Version, 30, y + 149, 270, 24, 9, Muted);
        Mark("BY floofyfox", 340, y + 149, 158, 24, 9, Muted, true).TextAlign = ContentAlignment.MiddleRight;
        if (Light) RefreshRuntime();
        ResumeLayout(true);
    }

    private Label Mark(string text, int x, int y, int w, int h, float size, Color color, bool bold = false, Control? parent = null)
    {
        var label = new Label
        {
            Text = text, TextAlign = ContentAlignment.MiddleLeft, ForeColor = color, UseMnemonic = false,
            Font = new Font(Font.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular),
            Bounds = new Rectangle(x, y, w, h)
        };
        (parent ?? this).Controls.Add(label);
        return label;
    }

    private Button ActionButton(string text, int x, int y, int w, int h, bool primary, Control? parent = null)
    {
        var button = new Button
        {
            Bounds = new Rectangle(x, y, w, h), Text = text, FlatStyle = FlatStyle.Flat,
            Font = new Font(Font, FontStyle.Bold), Cursor = Cursors.Hand,
            ForeColor = primary ? Color.White : Ink, BackColor = primary ? Blue : Color.White
        };
        button.FlatAppearance.BorderSize = primary ? 0 : 1;
        button.FlatAppearance.BorderColor = Color.FromArgb(201, 213, 234);
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(28, 78, 210) : Color.FromArgb(248, 250, 255);
        (parent ?? this).Controls.Add(button);
        return button;
    }

    private bool RefreshRuntime()
    {
        string? message;
        try { message = RuntimeCheck.RequiredAction(); }
        catch (Exception) { message = "無法讀取目前的 .NET 安裝位置。請改用完整版。"; }
        bool ready = message == null;
        _status.Text = ready ? ".NET 10 x64 已就緒" : "需要 .NET 10 x64 正式版";
        _status.ForeColor = ready ? Green : Color.FromArgb(143, 77, 15);
        _detail.Text = ready
            ? "將使用電腦現有的執行環境。\n程式只會安裝到目前使用的 Windows 帳號。"
            : message + "\n請選擇 Windows x64，安裝後按「重新檢查」。";
        _primary.Enabled = ready;
        return ready;
    }

    private void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            if (_complete) Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "無法開啟 " + target + "\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_installing) e.Cancel = true;
        base.OnFormClosing(e);
    }

    private async void InstallClicked(object? sender, EventArgs e)
    {
        if (_complete) { Open(Installation.AppPath); return; }
        if (_installing || (Light && !RefreshRuntime())) return;
        if (Process.GetProcessesByName("IPhoneBridge.Windows").Length > 0)
        {
            MessageBox.Show(this, "請先結束傳輸並關閉 iPhone Bridge，再繼續安裝。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string original = _primary.Text;
        _installing = true;
        _primary.Text = "正在安裝…";
        _close.Enabled = _primary.Enabled = _download.Enabled = _recheck.Enabled = false;
        _progress.Value = 0;
        _progress.Visible = true;
        try
        {
            var progress = new Progress<int>(value => _progress.Value = value);
            await Task.Run(() => Installation.Install(progress));
            _complete = true;
            _download.Visible = _recheck.Visible = false;
            _status.ForeColor = Green;
            _status.Text = "安裝完成";
            _detail.Text = "從開始功能表開啟 iPhone Bridge，選擇收件資料夾，\n再用手機掃描電腦上的 QR Code。";
            _primary.Text = "開啟 iPhone Bridge";
            _close.Text = "完成";
        }
        catch (Exception ex)
        {
            _primary.Text = original;
            _download.Enabled = _recheck.Enabled = true;
            MessageBox.Show(this, "安裝未完成。\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _progress.Visible = false;
            _close.Enabled = _primary.Enabled = true;
            _installing = false;
        }
    }
}
