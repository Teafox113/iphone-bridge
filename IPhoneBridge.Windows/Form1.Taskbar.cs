using System.Runtime.InteropServices;

namespace IPhoneBridge.Windows;

public sealed partial class Form1
{
    private readonly NotifyIcon _tray = new() { Text = Product };
    private readonly System.Windows.Forms.Timer _completionTimer = new() { Interval = 950 };
    private readonly System.Windows.Forms.Timer _hideIconTimer = new() { Interval = 30000 };
    private int _receivedFiles, _sentDownloads;
    private string? _completedFolder, _pendingFolder;
    private ITaskbarList3? _taskbar;
    private ProgressState _lastBarState;
    private int _lastBarPercent = -1;
    private static readonly uint TaskbarCreated = RegisterWindowMessage("TaskbarButtonCreated");

    private void BuildTaskbar()
    {
        _tray.Icon = Icon;
        _tray.BalloonTipClicked += (_, _) =>
        {
            RestoreWindow();
            // Use the folder associated with the notification, even after changing settings.
            if (_completedFolder is { } path && Directory.Exists(path))
            {
                try
                {
                    var info = new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                    info.ArgumentList.Add(path);
                    System.Diagnostics.Process.Start(info);
                }
                catch (Exception) { Notify("無法開啟資料夾，請確認該位置仍可使用。", true); }
            }
        };
        _tray.DoubleClick += (_, _) => RestoreWindow();
        _completionTimer.Tick += (_, _) =>
        {
            _completionTimer.Stop();
            int received = _receivedFiles, sent = _sentDownloads;
            _receivedFiles = _sentDownloads = 0;
            if (_closing || !_options.Notifications || received + sent == 0) return;
            string summary = received > 0 ? $"電腦已收齊 {received} 個檔案" : "";
            if (sent > 0) summary += (received > 0 ? "，" : "") + $"已送出 {sent} 個檔案到手機";
            _completedFolder = received > 0 ? _pendingFolder : null;
            try
            {
                _tray.Visible = true;
                _hideIconTimer.Stop();
                _hideIconTimer.Start();
                _tray.ShowBalloonTip(6000, Product + "  ·  傳輸完成",
                    summary + (received > 0 ? "。按一下開啟收件資料夾。" : "。請在手機確認儲存位置。"),
                    ToolTipIcon.Info);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Notify(summary + "。");
            }
        };
        _hideIconTimer.Tick += (_, _) => HideTrayIcon();
    }

    private void RestoreWindow()
    {
        if (_closing || IsDisposed) return;
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private void HideTrayIcon()
    {
        _hideIconTimer.Stop();
        _tray.Visible = false;
        _completedFolder = null;
    }

    // Called only for a successfully committed final file, never for individual chunks.
    private void QueueNotification(int received, int sent)
    {
        if (!_options.Notifications || _closing || !Running) return;
        _receivedFiles += received;
        if (received > 0) _pendingFolder = _destination;
        _sentDownloads += sent;
        _completionTimer.Stop();
        _completionTimer.Start();
    }

    private void SetTaskbar(int? percent)
    {
        if (_taskbar == null || !IsHandleCreated || _closing) return;
        bool simultaneous = _uploads + _downloads > 1;
        bool paused = !_batchTimer.Enabled && _uploads + _downloads == 0 && _server.PendingTransfers > 0;
        var state = !Running || _busy ? ProgressState.None
            : paused ? ProgressState.Paused
            : _uploads + _downloads == 0 && !_batchTimer.Enabled ? ProgressState.None
            : simultaneous || !percent.HasValue ? ProgressState.Indeterminate
            : ProgressState.Normal;
        int value = paused ? Math.Max(1, _lastBarPercent) : percent.GetValueOrDefault();
        if (_lastBarState == state && _lastBarPercent == value) return;
        try
        {
            if (state != _lastBarState) _taskbar.SetProgressState(Handle, state);
            if (state is ProgressState.Normal or ProgressState.Paused)
                _taskbar.SetProgressValue(Handle, (ulong)Math.Clamp(value, 0, 100), 100);
            _lastBarPercent = state == ProgressState.None ? -1 : value;
            _lastBarState = state;
        }
        catch (COMException) { ReleaseTaskbar(); }
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (TaskbarCreated == 0 || m.Msg != TaskbarCreated || _closing || IsDisposed || Disposing) return;
        ReleaseTaskbar();
        try
        {
            var cls = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11D0-958A-006097C9A090"), true)!;
            _taskbar = (ITaskbarList3)Activator.CreateInstance(cls)!;
            _taskbar.HrInit();
            if (_rate != null) UpdateProgress();
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or System.Reflection.TargetInvocationException)
        {
            // A missing or restarted Explorer shell must not interrupt a transfer.
            ReleaseTaskbar();
        }
    }

    private void ReleaseTaskbar()
    {
        if (_taskbar != null) Marshal.ReleaseComObject(_taskbar);
        _taskbar = null;
        _lastBarState = ProgressState.None;
        _lastBarPercent = -1;
    }

    private void DisposeTaskbar()
    {
        _completionTimer.Dispose();
        _hideIconTimer.Dispose();
        _tray.Dispose();
        ReleaseTaskbar();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    private enum ProgressState : uint { None = 0, Indeterminate = 1, Normal = 2, Paused = 8 }

    // ITaskbarList, ITaskbarList2 and the first two ITaskbarList3 methods in vtable order.
    [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(nint window);
        void DeleteTab(nint window);
        void ActivateTab(nint window);
        void SetActiveAlt(nint window);
        void MarkFullscreenWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        void SetProgressValue(nint window, ulong completed, ulong total);
        void SetProgressState(nint window, ProgressState state);
    }
}
