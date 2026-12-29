namespace IPhoneBridge.Windows;

public sealed partial class Form1
{
    private TransferOptions _options = new();
    private BridgeTls? _tls;
    private BridgeButton _optionsButton = null!, _deviceButton = null!;
    private Label _rate = null!;
    private DeviceDialog? _devices;
    private bool _hasNewText, _autoStopping;
    private readonly System.Windows.Forms.Timer _serviceTimer = new() { Interval = 1000 };
    private readonly TransferMeter _incomingRate = new(), _outgoingRate = new();
    private TransferProgress? _downloadProgress;

    private void BuildOptions()
    {
        _optionsButton = ActionButton(_page, "傳輸設定", ActionStyle.Subtle, (_, _) => EditOptions());
        _deviceButton = ActionButton(_page, "裝置與訊息", ActionStyle.Subtle, (_, _) => OpenDevices());
        _tips.SetToolTip(_optionsButton, "收件分類、自動停止、HTTPS 加密");
        _tips.SetToolTip(_deviceButton, "查看各手機的配對狀態、撤銷配對或傳送文字與網址");
        _rate = Caption(_receiver, "", "muted");
        _server.AutoStop = _options.Stop;
        _server.MessagesChanged += () => OnUi(() =>
        {
            if (!Running || _sessions == 0) return;
            _hasNewText = (WindowState == FormWindowState.Minimized ||
                _devices is not { Visible: true, WindowState: not FormWindowState.Minimized }) &&
                _server.Devices().Any(d => _server.Messages(d.Id).LastOrDefault() is { FromPc: false });
            UpdateDevicesButton();
        });
        _server.DownloadProgress += progress => OnUi(() =>
        {
            if (!Running) return;
            _downloadProgress = progress;
            if (progress.Saved) QueueNotification(0, 1);
            _outgoingRate.Record(progress);
            UpdateProgress();
        });
        _serviceTimer.Tick += async (_, _) =>
        {
            if (!Running || _busy || _closing || _autoStopping) return;
            if (_uploads != 0 || _downloads != 0) UpdateProgress();
            if (!_noticeTimer.Enabled) ShowDefaultNotice();
            if (_options.Stop == "manual" || HasTransfers || !Enabled) return;
            // Check again immediately before shutdown so a new device or chunk resets the grace period.
            if (Countdown() != TimeSpan.Zero || !_server.CanAutoStop(_options.Stop == "batch", IdleLimit())) return;
            _autoStopping = true;
            try { await ToggleAsync(); }
            finally { _autoStopping = false; }
        };
    }

    private TimeSpan IdleLimit() => TimeSpan.FromMinutes(_options.Stop == "idle30" ? 30 : 10);

    private TimeSpan? Countdown() => Running && _options.Stop != "manual"
        ? _server.TimeUntilStop(_options.Stop == "batch", IdleLimit()) : null;

    private string SettingsSummary()
    {
        string transport = _options.Encrypted ? "HTTPS 加密" : "HTTP 未加密";
        string stop = _options.StopDescription;
        if (Countdown() is { } remaining)
        {
            int seconds = Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds));
            stop = $"{seconds / 60:00}:{seconds % 60:00} 後停收";
        }
        return $"{transport}  ·  {_options.FolderDescription}  ·  {stop}";
    }

    private void UpdateDevicesButton()
    {
        if (_sessions == 0 || !Running) _hasNewText = false;
        _deviceButton.Text = _deviceButton.AccessibleName = _hasNewText ? "● 新訊息" : "裝置與訊息";
        _deviceButton.Enabled = !_busy;
        _deviceButton.Kind = _hasNewText ? ActionStyle.Primary : ActionStyle.Subtle;
        _deviceButton.Invalidate();
        _optionsButton.Enabled = !_busy;
    }

    private void OpenDevices()
    {
        if (!Running)
        {
            Notify("請先啟動接收並用手機掃碼，再開啟「裝置與訊息」。");
            return;
        }
        _hasNewText = false;
        UpdateDevicesButton();
        if (_devices is null || _devices.IsDisposed)
        {
            _devices = new DeviceDialog(_server, _theme) { Icon = Icon };
            _devices.Activated += (_, _) => { _hasNewText = false; UpdateDevicesButton(); };
            _devices.FormClosed += (_, _) => _devices = null;
            _devices.Show(this);
        }
        else
        {
            if (_devices.WindowState == FormWindowState.Minimized) _devices.WindowState = FormWindowState.Normal;
            _devices.Activate();
        }
    }

    private bool EditOptions()
    {
        using var dialog = new TransferOptionsDialog(_theme, _options, _chosen?.Address, Running) { Icon = Icon };
        var wasRunning = Running;
        if (dialog.ShowDialog(this) != DialogResult.OK || _closing || wasRunning != Running)
        {
            dialog.SelectedTls?.Dispose();
            return false;
        }
        _options = dialog.Options;
        if (!_options.Notifications)
        {
            _completionTimer.Stop();
            _receivedFiles = _sentDownloads = 0;
            HideTrayIcon();
        }
        _server.AutoStop = _options.Stop;
        if (!Running)
        {
            _tls?.Dispose();
            _tls = dialog.SelectedTls;
        }
        _noticeTimer.Stop();
        SaveSettings();
        UpdateState();
        return true;
    }

    private bool EnsureCertificate()
    {
        if (_options.Encrypted && _tls == null)
        {
            if (_options.Security == "pfx")
            {
                if (!EditOptions()) return false;
            }
            else _tls = _options.CreateTls("");
        }
        if (_options.Encrypted && _tls == null) throw new InvalidOperationException("請重新選擇伺服器憑證。");
        _tls?.Validate(_chosen?.Address);
        return true;
    }

    private sealed class TransferMeter
    {
        private readonly Queue<(long At, long Bytes)> _samples = [];
        private long _latest, _lastBytes;
        private long? _total;
        private string _file = "";

        public void Reset() { _samples.Clear(); _latest = _lastBytes = 0; _file = ""; }

        public void Record(TransferProgress value)
        {
            long now = Environment.TickCount64;
            if (value.Total != _total || value.Received < _lastBytes || now - _latest > 5000 ||
                (_file != value.Name && value.Count == 1)) Reset();
            _latest = now;
            _lastBytes = value.Received;
            _file = value.Name;
            _total = value.Total;
            _samples.Enqueue((now, _lastBytes));
            while (_samples.Count > 2 && _samples.Peek().At < now - 4500) _samples.Dequeue();
        }

        public string Describe()
        {
            if (!_samples.TryPeek(out var first) || _latest - first.At < 600) return "正在估算速度…";
            var now = Environment.TickCount64;
            if (now - _latest > 4000) return "等待傳輸資料…";
            double rate = (_lastBytes - first.Bytes) * 1000d / Math.Max(1, Math.Max(_latest, now - 250) - first.At);
            if (rate <= 0) return "正在估算速度…";
            var text = rate >= 1048576 ? $"{rate / 1048576:0.#} MiB/s" : $"{rate / 1024:0.#} KiB/s";
            if (_total is not long total || total <= _lastBytes) return text;
            var seconds = Math.Ceiling((total - _lastBytes) / rate);
            var remaining = seconds < 60 ? $"{seconds:0} 秒" : seconds < 3600 ? $"{Math.Ceiling(seconds / 60):0} 分鐘"
                : seconds < 86400 ? $"{seconds / 3600:0.#} 小時" : "超過一天";
            return text + "  ·  剩餘約 " + remaining;
        }
    }
}
