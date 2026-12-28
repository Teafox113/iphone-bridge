using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace IPhoneBridge.Windows;

internal sealed class DeviceDialog : Form
{
    private const int MaxText = 2000;
    private const string Privacy = "僅保留最近 30 則，解除配對或停止接收後清除。";
    private readonly LocalTransferServer _server;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1500 };
    private readonly BridgePanel _devices = new(), _chat = new();
    private readonly ListBox _list = new()
    {
        BorderStyle = BorderStyle.None, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed,
        AccessibleName = "已配對的手機", DisplayMember = nameof(DeviceInfo.Name)
    };
    private readonly Panel _thread = new() { AutoScroll = true, TabStop = false };
    private readonly Panel _paper = new();
    private readonly TextBox _input = new()
    {
        Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
        PlaceholderText = "輸入文字或網址", AccessibleName = "訊息內容", AccessibleDescription = "按 Ctrl + Enter 傳送"
    };
    private readonly Label _title = Caption("配對裝置"), _count = Caption("", true),
        _emptyDevices = Caption("等待手機掃描 QR Code", false, true),
        _recipient = Caption("文字與網址"), _hint = Caption(Privacy),
        _emptyThread = Caption("", false, true), _limit = Caption("", true);
    private readonly BridgeButton _revoke = Button("解除配對", ActionStyle.Subtle),
        _send = Button("傳送", ActionStyle.Primary);
    private readonly Dictionary<string, string> _drafts = [];
    private readonly Dictionary<string, DateTime> _seen = [];
    private readonly HashSet<string> _unread = [];
    private readonly List<MessageRow> _rows = [];
    private readonly List<Font> _fonts = [];
    private BridgeStyle _theme;
    private string? _target;
    private Font _regular = null!, _bold = null!, _small = null!;
    private int _messagesDirty = 1;
    private long _hintUntil;
    private bool _syncing, _arranging, _hadSelection, _readingPaused;

    public DeviceDialog(LocalTransferServer server, BridgeStyle theme)
    {
        _server = server;
        _theme = theme;
        Text = "配對裝置與訊息  ·  iPhone Bridge";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        KeyPreview = true;
        var working = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(U(458), Math.Min(U(712), Math.Max(U(480), working.Height - U(96))));
        Controls.AddRange([_title, _count, _devices, _chat]);
        _devices.Controls.AddRange([_list, _emptyDevices]);
        _chat.Controls.AddRange([_recipient, _revoke, _thread, _emptyThread, _input, _send, _limit, _hint]);
        _thread.Controls.Add(_paper);
        _chat.Paint += (_, e) =>
        {
            var r = Rectangle.Inflate(_input.Bounds, U(10), U(8));
            BridgeStyle.PaintBox(e.Graphics, r, _theme.Tint, _theme.Pixel ? 0 : U(9),
                _input.Focused ? _theme.Accent : _theme.Line, _input.Focused ? U(2) : 1);
        };
        _input.GotFocus += (_, _) => _chat.Invalidate();
        _input.LostFocus += (_, _) => _chat.Invalidate();
        _input.TextChanged += (_, _) => UpdateComposer();
        _input.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || !e.Control) return;
            e.Handled = e.SuppressKeyPress = true;
            Send();
        };
        _list.DrawItem += DrawDevice;
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (!_syncing) SelectDevice((_list.SelectedItem as DeviceInfo)?.Id);
        };
        _revoke.Click += (_, _) => Revoke();
        _send.Click += (_, _) => Send();
        _timer.Tick += (_, _) => Sync();
        _server.MessagesChanged += InvalidateMessages;
        SizeChanged += (_, _) => { Arrange(); RefreshOnRestore(); };
        VisibleChanged += (_, _) => RefreshOnRestore();
        Activated += (_, _) => RefreshOnRestore();
        DpiChanged += (_, _) => BeginInvoke(() => { if (!IsDisposed) ApplyTheme(_theme); });
        Shown += (_, _) => { ApplyTheme(_theme); _timer.Start(); Sync(); };
        ApplyTheme(theme);
        SelectDevice(null);
    }

    private int U(int n) => LogicalToDeviceUnits(n);

    private static Label Caption(string text, bool right = false, bool center = false) => new()
    {
        Text = text, AutoEllipsis = true, UseMnemonic = false,
        TextAlign = right ? ContentAlignment.MiddleRight : center ? ContentAlignment.MiddleCenter : ContentAlignment.MiddleLeft
    };

    private static BridgeButton Button(string text, ActionStyle kind) =>
        new() { Text = text, Kind = kind, AccessibleName = text };

    public void ApplyTheme(BridgeStyle theme)
    {
        _theme = theme;
        Font Face(float size, bool bold = false)
        {
            var family = theme.Pixel ? "Consolas" : "Microsoft JhengHei UI";
            var cached = _fonts.FirstOrDefault(f => f.OriginalFontName == family && f.Size == size && f.Bold == bold);
            if (cached != null) return cached;
            var face = new Font(family, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            _fonts.Add(face);
            return face;
        }
        _regular = Face(10);
        _bold = Face(10, true);
        _small = Face(9);
        MinimumSize = SizeFromClientSize(new Size(U(364), U(442)));
        BackColor = _title.BackColor = _count.BackColor = theme.Page;
        _title.Font = Face(17, true);
        _count.Font = _bold;
        _title.ForeColor = _recipient.ForeColor = _list.ForeColor = _input.ForeColor = theme.Ink;
        _count.ForeColor = theme.Accent;
        _list.Font = _input.Font = _regular;
        _recipient.Font = Face(11, true);
        _list.ItemHeight = U(49);
        _recipient.BackColor = _list.BackColor = _thread.BackColor = _paper.BackColor = theme.Panel;
        _input.BackColor = theme.Tint;
        foreach (var card in new[] { _devices, _chat })
        {
            card.BackColor = theme.Page;
            card.StyleSet = theme;
        }
        foreach (var label in new[] { _emptyDevices, _emptyThread, _hint, _limit })
        {
            label.ForeColor = theme.Muted;
            label.BackColor = theme.Panel;
            label.Font = label == _hint || label == _limit ? _small : _regular;
        }
        foreach (var button in new[] { _send, _revoke })
        {
            button.StyleSet = theme;
            button.BackColor = theme.Panel;
            button.Font = _bold;
        }
        foreach (var row in _rows) row.Style(theme, _regular, _small);
        UpdateComposer();
        Arrange();
        Invalidate(true);
    }

    private void Arrange()
    {
        if (_arranging || _regular == null || WindowState == FormWindowState.Minimized) return;
        _arranging = true;
        try
        {
            int w = ClientSize.Width - U(32), h = ClientSize.Height;
            int count = Math.Clamp(_list.Items.Count, 1, h >= U(630) ? 3 : h >= U(530) ? 2 : 1);
            int listHeight = _list.ItemHeight * count;
            _title.SetBounds(U(19), U(10), w - U(138), U(40));
            _count.SetBounds(U(16) + w - U(150), U(10), U(146), U(40));
            _devices.SetBounds(U(16), U(58), w, listHeight + U(20));
            _list.SetBounds(U(10), U(10), w - U(20), listHeight);
            _emptyDevices.Bounds = _list.Bounds;
            var top = _devices.Bottom + U(12);
            _chat.SetBounds(U(16), top, w, Math.Max(U(238), h - top - U(16)));
            _recipient.SetBounds(U(16), U(10), w - U(137), U(34));
            _revoke.SetBounds(w - U(110), U(10), U(96), U(34));
            int composer = _chat.Height - U(111);
            _thread.SetBounds(U(12), U(51), w - U(24), composer - U(64));
            _emptyThread.Bounds = _thread.Bounds;
            _input.SetBounds(U(25), composer + U(8), w - U(143), U(51));
            _send.SetBounds(w - U(98), composer, U(84), U(40));
            _limit.SetBounds(w - U(110), composer + U(42), U(94), U(23));
            _hint.SetBounds(U(16), _chat.Height - U(39), w - U(32), U(30));
            _chat.Invalidate();
            ArrangeMessages(false);
        }
        finally { _arranging = false; }
    }

    private void ArrangeMessages(bool newest)
    {
        int scroll = -_thread.AutoScrollPosition.Y;
        bool atBottom = _paper.Height - scroll <= _thread.ClientSize.Height + U(16);
        int width = Math.Max(U(180), _thread.Width - SystemInformation.VerticalScrollBarWidth - U(3));
        int y = 0;
        _paper.SuspendLayout();
        foreach (var row in _rows)
        {
            var gap = U(35);
            row.SetBounds(row.Message.FromPc ? gap : 0, y, width - gap, row.Height);
            row.Fit();
            y += row.Height + U(8);
        }
        _paper.Size = new Size(width, y);
        _paper.ResumeLayout();
        _thread.AutoScrollPosition = new Point(0, newest || atBottom ? y : scroll);
    }

    // Events can arrive on any Kestrel thread. Snapshot only on the UI timer,
    // so a burst of messages cannot queue a burst of layout work.
    private void InvalidateMessages() => Interlocked.Exchange(ref _messagesDirty, 1);

    private static bool Online(DeviceInfo device) =>
        device.Busy || DateTime.Now - device.LastSeen < TimeSpan.FromSeconds(30);

    private bool ReadingPaused => !Visible || WindowState == FormWindowState.Minimized ||
        Owner?.WindowState == FormWindowState.Minimized;

    private void RefreshOnRestore()
    {
        if (Disposing || IsDisposed || !_timer.Enabled) return;
        if (ReadingPaused) _readingPaused = true;
        else if (_readingPaused) Sync();
    }

    private void Sync()
    {
        if (!_server.IsRunning) { Close(); return; }
        // An owned window can be hidden when Windows minimizes the main form.
        // Keep purging revoked sessions while hidden, without acknowledging new messages.
        bool resumed = _readingPaused && !ReadingPaused;
        _readingPaused = ReadingPaused;
        var devices = _server.Devices();
        bool changed = _list.Items.Count != devices.Count ||
            !_list.Items.Cast<DeviceInfo>().Select(d => d.Id).SequenceEqual(devices.Select(d => d.Id));
        bool messages = Interlocked.Exchange(ref _messagesDirty, 0) != 0 || changed || resumed;
        if (changed)
        {
            var ids = devices.Select(device => device.Id).ToHashSet();
            foreach (var id in _drafts.Keys.Where(id => !ids.Contains(id)).ToArray()) _drafts.Remove(id);
            foreach (var id in _seen.Keys.Where(id => !ids.Contains(id)).ToArray()) _seen.Remove(id);
            _unread.RemoveWhere(id => !ids.Contains(id));
            int position = _list.TopIndex;
            _syncing = true;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var device in devices) _list.Items.Add(device);
            _list.SelectedIndex = _list.Items.Cast<DeviceInfo>().ToList().FindIndex(device => device.Id == _target);
            if (_list.SelectedIndex < 0 && !_hadSelection && devices.Count == 1) _list.SelectedIndex = 0;
            if (devices.Count != 0) _list.TopIndex = Math.Clamp(position, 0, devices.Count - 1);
            _list.EndUpdate();
            _syncing = false;
            Arrange();
            SelectDevice((_list.SelectedItem as DeviceInfo)?.Id);
        }
        else
        {
            // Refresh drawing data without re-adding items or disturbing keyboard focus.
            _syncing = true;
            for (int i = 0; i < devices.Count; i++)
                if (_list.Items[i] is DeviceInfo old && old != devices[i]) _list.Items[i] = devices[i];
            _syncing = false;
        }

        if (messages)
        {
            foreach (var device in devices)
            {
                var items = _server.Messages(device.Id);
                if (device.Id == _target) ShowMessages(items);
                else UpdateReadState(device.Id, items);
            }
        }
        _list.Visible = devices.Count != 0;
        _emptyDevices.Visible = devices.Count == 0;
        _count.Text = $"{devices.Count(Online)} 在線  ·  {devices.Count} 已配對";
        if (Environment.TickCount64 >= _hintUntil) _hint.Text = ComposerHint();
        _list.Invalidate();
    }

    private void SelectDevice(string? id)
    {
        if (_target != id)
        {
            if (_target is { } old && _list.Items.Cast<DeviceInfo>().Any(d => d.Id == old))
            {
                if (_input.TextLength > 0) _drafts[old] = _input.Text;
                else _drafts.Remove(old);
            }
            _target = id;
            _hadSelection |= id != null;
            _input.Text = id == null ? "" : _drafts.GetValueOrDefault(id, "");
            _input.ClearUndo();
            _input.SelectionStart = _input.TextLength;
            ClearRows();
            _hint.Text = Privacy;
            _hintUntil = 0;
        }
        _recipient.Text = _list.SelectedItem is DeviceInfo selected ? selected.Name : "文字與網址";
        _input.Enabled = _revoke.Enabled = id != null;
        ShowMessages(id == null ? [] : _server.Messages(id), newest: true);
        UpdateComposer();
        _list.Invalidate();
    }

    private string ComposerHint() => _input.TextLength > MaxText ? "文字過長，請縮短至 2,000 字內再傳送。"
        : _input.TextLength > 0 ? "Ctrl + Enter 傳送，Enter 換行。" : Privacy;

    private void UpdateComposer()
    {
        int length = _input.TextLength;
        _limit.Text = $"{length} / {MaxText}";
        bool valid = length <= MaxText;
        _limit.ForeColor = valid ? _theme.Muted : _theme.Accent;
        bool enabled = _target != null && valid && !string.IsNullOrWhiteSpace(_input.Text);
        _send.Enabled = enabled;
        _send.Kind = enabled ? ActionStyle.Primary : ActionStyle.Subtle;
        _send.Invalidate();
        if (Environment.TickCount64 >= _hintUntil || !valid) _hint.Text = ComposerHint();
    }

    private void UpdateReadState(string id, IReadOnlyList<BridgeMessage> items)
    {
        var last = items.LastOrDefault(m => !m.FromPc);
        if (id == _target && !ReadingPaused)
        {
            _unread.Remove(id);
            if (last != null) _seen[id] = last.Time;
        }
        else if (last != null && last.Time > _seen.GetValueOrDefault(id)) _unread.Add(id);
    }

    private void ShowMessages(IReadOnlyList<BridgeMessage> items, bool newest = false)
    {
        if (_target != null) UpdateReadState(_target, items);
        _emptyThread.Text = _target == null ? "選擇一台手機來傳送文字或網址" : "還沒有訊息\n只會傳給目前選取的手機";
        _emptyThread.Visible = items.Count == 0;
        _thread.Visible = items.Count > 0;
        if (_rows.Select(r => r.Message).SequenceEqual(items)) return;

        // Retain existing controls and any user text selection as new messages arrive.
        while (_rows.Count > 0 && (items.Count == 0 || _rows[0].Message != items[0]))
        {
            _rows[0].Dispose();
            _rows.RemoveAt(0);
        }
        if (!items.Take(_rows.Count).SequenceEqual(_rows.Select(r => r.Message))) ClearRows();
        for (var i = _rows.Count; i < items.Count; i++)
        {
            var row = new MessageRow(items[i], Copy);
            row.Style(_theme, _regular, _small);
            _rows.Add(row);
            _paper.Controls.Add(row);
        }
        ArrangeMessages(newest);
    }

    private void Send()
    {
        if (_target is not { } id || !_send.Enabled || !_server.IsRunning) return;
        if (!_server.SendText(id, _input.Text))
        {
            Notice("無法傳送。請確認手機仍已配對。");
            Sync();
            return;
        }
        _input.Clear();
        _input.ClearUndo();
        _drafts.Remove(id);
        ShowMessages(_server.Messages(id), newest: true);
        _input.Focus();
        Notice("訊息已加入對話，手機回到傳輸頁面即可查看。");
    }

    private void Revoke()
    {
        if (_list.SelectedItem is not DeviceInfo device) return;
        var answer = MessageBox.Show(this,
            $"解除與「{device.Name}」的配對？\n\n會中斷這台手機的傳輸，清除未完成的檔案與對話紀錄。已存好的檔案會保留。\n\n本次連線碼仍可重新配對。",
            "解除配對", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes || IsDisposed || !_server.IsRunning) return;
        bool revoked = _server.RevokeDevice(device.Id);
        Sync();
        if (!IsDisposed) Notice(revoked ? "已解除配對。" : "這台手機已中斷連線。");
    }

    private void Copy(string text)
    {
        if (_target is not { } id || !_server.IsRunning || !_server.Messages(id).Any(m => m.Text == text))
        {
            Sync();
            if (!IsDisposed) Notice("訊息已不在本次對話中。");
            return;
        }
        try { Clipboard.SetText(text); Notice("已複製到剪貼簿。"); }
        catch (ExternalException) { Notice("剪貼簿忙碌中，請稍後再試。"); }
    }

    private void Notice(string text)
    {
        _hint.Text = text;
        _hintUntil = Environment.TickCount64 + 3600;
    }

    private void DrawDevice(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count || _list.Items[e.Index] is not DeviceInfo device) return;
        var t = _theme;
        var g = e.Graphics;
        var r = e.Bounds;
        g.SmoothingMode = t.Pixel ? SmoothingMode.None : SmoothingMode.AntiAlias;
        using var bg = new SolidBrush(t.Panel);
        g.FillRectangle(bg, r);
        if ((e.State & DrawItemState.Selected) != 0)
            BridgeStyle.PaintBox(g, Rectangle.Inflate(r, -1, -1), t.Tint, t.Pixel ? 0 : U(9), t.Accent);
        int y = r.Top + U(9);
        var icon = new Rectangle(U(11), y, U(20), U(31));
        BridgeStyle.PaintBox(g, icon, t.Tint, t.Pixel ? 0 : U(5), t.Accent, U(2));
        using var ink = new SolidBrush(t.Accent);
        g.FillRectangle(ink, icon.Left + U(7), icon.Bottom - U(6), U(6), U(2));
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        var name = new Rectangle(U(43), r.Top + U(3), r.Width - U(135), U(23));
        var meta = new Rectangle(name.X, name.Bottom, name.Width, U(19));
        var state = new Rectangle(r.Right - U(81), r.Top + U(12), U(69), U(25));
        bool online = Online(device);
        bool unread = _unread.Contains(device.Id);
        var activity = device.Busy ? "傳輸中" : online ? "在線" : "離線";
        var last = device.LastSeen.Date == DateTime.Today ? $"{device.LastSeen:HH:mm}" : $"{device.LastSeen:MM/dd HH:mm}";
        TextRenderer.DrawText(g, device.Name, _bold, name, t.Ink, flags);
        TextRenderer.DrawText(g, $"已收 {device.Received} 個  ·  最近 {last}", _small, meta, t.Muted, flags);
        BridgeStyle.PaintBox(g, state, online ? t.GoodBg : t.Page, t.Pixel ? 0 : U(12));
        TextRenderer.DrawText(g, activity, _small, state, online ? t.Good : t.Muted, flags | TextFormatFlags.HorizontalCenter);
        if (unread) g.FillEllipse(ink, state.Left - U(10), state.Top + U(9), U(7), U(7));
        e.DrawFocusRectangle();
    }

    private void ClearRows()
    {
        foreach (var row in _rows) row.Dispose();
        _rows.Clear();
        _paper.Height = 0;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
        Close();
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            _server.MessagesChanged -= InvalidateMessages;
            _timer.Dispose();
            _drafts.Clear();
            _seen.Clear();
            _unread.Clear();
            _rows.Clear();
            foreach (var font in _fonts) font.Dispose();
            _fonts.Clear();
        }
        base.Dispose(disposing);
    }

    private sealed class MessageRow : Panel
    {
        public readonly BridgeMessage Message;
        private readonly Label _time = Caption("");
        private readonly BridgeButton _copy = Button("複製", ActionStyle.Plain);
        private readonly TextBox _body = new()
        {
            Multiline = true, ReadOnly = true, WordWrap = true, BorderStyle = BorderStyle.None, TabStop = true
        };
        private BridgeStyle _theme = null!;
        private Color _fill;

        public MessageRow(BridgeMessage message, Action<string> copy)
        {
            DoubleBuffered = ResizeRedraw = true;
            Message = message;
            _time.Text = $"{(message.FromPc ? "電腦" : "手機")}   {message.Time:HH:mm}";
            _body.AccessibleName = _time.Text;
            _body.Text = message.Text.ReplaceLineEndings(Environment.NewLine);
            _copy.Click += (_, _) => copy(message.Text);
            Controls.AddRange([_time, _copy, _body]);
        }

        public void Style(BridgeStyle theme, Font regular, Font small)
        {
            _theme = _copy.StyleSet = theme;
            _fill = Message.FromPc ? theme.Tint : theme.Page;
            BackColor = theme.Panel;
            _body.BackColor = _time.BackColor = _copy.BackColor = _fill;
            _time.ForeColor = Message.FromPc ? theme.Accent : theme.Muted;
            _body.ForeColor = theme.Ink;
            _body.Font = regular;
            _copy.Font = _time.Font = small;
            Invalidate(true);
        }

        public void Fit()
        {
            int U(int n) => LogicalToDeviceUnits(n);
            _time.SetBounds(U(12), U(5), Width - U(80), U(26));
            _copy.SetBounds(Width - U(65), U(5), U(55), U(26));
            _body.SetBounds(U(12), U(34), Width - U(24), U(25));
            int lines = _body.GetLineFromCharIndex(_body.TextLength) + 1;
            _body.ScrollBars = lines > 7 ? ScrollBars.Vertical : ScrollBars.None;
            _body.Height = Math.Clamp(lines, 1, 7) * _body.Font.Height + U(5);
            Height = _body.Bottom + U(10);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = _theme.Pixel ? SmoothingMode.None : SmoothingMode.AntiAlias;
            BridgeStyle.PaintBox(e.Graphics, ClientRectangle, _fill, _theme.Pixel ? 0 : LogicalToDeviceUnits(12));
            base.OnPaint(e);
        }
    }
}
