namespace IPhoneBridge.Windows;

public sealed partial class Form1
{
    private readonly BridgePanel _sharing = new();
    private readonly ListBox _shared = new()
    {
        BorderStyle = BorderStyle.None, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed,
        AccessibleName = "分享給手機的檔案", DisplayMember = nameof(SharedFile.Name)
    };
    private BridgeButton _toPc = null!, _toPhone = null!, _pick = null!, _revoke = null!,
        _clearShares = null!, _qrToggle = null!;
    private Label _shareTitle = null!, _shareHint = null!, _shareEmpty = null!, _shareFooter = null!;
    private bool _sending;

    private void BuildSharing()
    {
        _qrToggle = ActionButton(_receiver, "顯示 QR", ActionStyle.Subtle, (_, _) =>
        {
            _showQr = !_showQr;
            UpdateState();
        });
        _toPc = ActionButton(_page, "從手機接收", ActionStyle.Primary, (_, _) => SelectDirection(false));
        _toPhone = ActionButton(_page, "傳到手機", ActionStyle.Subtle, (_, _) => SelectDirection(true));
        _tips.SetToolTip(_toPhone, "電腦選擇要提供下載的檔案，已配對的手機即可接收。");
        _page.Controls.Add(_sharing);
        _shareTitle = Caption(_sharing, "傳到手機", "title");
        _shareHint = Caption(_sharing, "", "muted");
        _pick = ActionButton(_sharing, "選擇檔案", ActionStyle.Primary, (_, _) => PickShares());
        _shareEmpty = Caption(_sharing, "", "strong", ContentAlignment.MiddleCenter);
        _shareEmpty.BackColor = _theme.Tint;
        _shareEmpty.Cursor = Cursors.Hand;
        _shareEmpty.Click += (_, _) => PickShares();
        _shareFooter = Caption(_sharing, "", "muted");
        _sharing.Controls.Add(_shared);
        _revoke = ActionButton(_sharing, "撤回選取", ActionStyle.Subtle, (_, _) => Revoke(false));
        _clearShares = ActionButton(_sharing, "全部撤回", ActionStyle.Plain, (_, _) => Revoke(true));
        _shared.DrawItem += DrawShare;
        _shared.SelectedIndexChanged += (_, _) =>
        {
            _revoke.Enabled = _shared.SelectedIndex >= 0;
            _tips.SetToolTip(_shared, (_shared.SelectedItem as SharedFile)?.Name ?? "");
        };
        _shared.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Delete) return;
            e.Handled = e.SuppressKeyPress = true;
            Revoke(false);
        };

        // Only accept an explicit drop on the sharing card. Never share the receive folder.
        foreach (Control target in new Control[] { _sharing, _shareEmpty, _shared, _shareTitle, _shareHint, _pick })
        {
            target.AllowDrop = true;
            target.DragEnter += (_, e) =>
                e.Effect = Running && !_busy && e.Data?.GetDataPresent(DataFormats.FileDrop) == true
                    ? DragDropEffects.Copy : DragDropEffects.None;
            target.DragDrop += (_, e) =>
            {
                if (e.Data?.GetData(DataFormats.FileDrop) is string[] files) OfferFiles(files);
            };
        }
    }

    private void SelectDirection(bool toPhone)
    {
        _sending = toPhone;
        UpdateState();
        _scroll.ScrollControlIntoView(toPhone ? _pick : _choose);
    }

    private void UpdateSharing()
    {
        bool any = _shared.Items.Count > 0;
        _toPc.Kind = _sending ? ActionStyle.Subtle : ActionStyle.Primary;
        _toPhone.Kind = _sending ? ActionStyle.Primary : ActionStyle.Subtle;
        _toPhone.Text = _toPhone.AccessibleName = any ? $"傳到手機  ·  {_shared.Items.Count}" : "傳到手機";
        _toPc.Invalidate();
        _toPhone.Invalidate();
        _sharing.Visible = _sending;
        _folder.Visible = _history.Visible = !_sending;
        _pick.Enabled = !_busy && (Running || _chosen != null);
        _pick.Text = _pick.AccessibleName = Running ? "選擇檔案" : "啟動接收";
        _shareHint.Text = !Running ? "開啟接收，再用手機相機掃碼。配對後可雙向傳檔。"
            : "本次所有已配對的手機都能下載。請在手機按「從電腦接收」。";
        _shareEmpty.Text = Running ? "＋  拖入檔案，或按這裡選擇" : "開啟接收並顯示 QR Code";
        _shareEmpty.BackColor = _theme.Tint;
        _shareEmpty.ForeColor = _theme.Accent;
        _shareEmpty.Enabled = _pick.Enabled;
        _shareEmpty.Visible = !any;
        _shared.Visible = _revoke.Visible = _clearShares.Visible = _shareFooter.Visible = any;
        _revoke.Enabled = !_busy && _shared.SelectedIndex >= 0;
        _clearShares.Enabled = any && !_busy;
        _shareFooter.Text = _downloads > 0 ? $"下載中  ·  {_downloads}" : $"分享中  ·  {_shared.Items.Count} / 50";
    }

    private async void PickShares()
    {
        if (_busy || _closing) return;
        if (!Running)
        {
            await ToggleAsync();
            return;
        }
        using var dialog = new OpenFileDialog
        {
            Title = "選擇要分享給本次所有配對手機的檔案",
            Multiselect = true, CheckFileExists = true, RestoreDirectory = true, DereferenceLinks = false
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) OfferFiles(dialog.FileNames);
    }

    private void OfferFiles(string[] paths)
    {
        if (!Running || _closing || _busy || paths.Length == 0) return;
        if (paths.Length > 50)
        {
            MessageBox.Show(this, "一次最多分享 50 個檔案，請減少選取數量。", Product);
            return;
        }
        var summary = string.Join(Environment.NewLine, paths.Take(3).Select(path => "• " + Path.GetFileName(path)));
        if (paths.Length > 3) summary += $"\n…共 {paths.Length} 個檔案";
        var sessionUrl = _url;
        if (MessageBox.Show(this,
            $"{summary}\n\n本次已配對及之後掃碼的手機都能下載這些檔案。分享期間原檔會以唯讀方式開啟，撤回分享後即可編輯。\n\n確定分享嗎？",
            "傳到手機", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes
            || !Running || sessionUrl != _url || _busy || _closing) return;

        int before = _shared.Items.Count;
        int failed = 0;
        string? message = null;
        foreach (var path in paths)
        {
            try { _server.Shares.Add(path); }
            catch (InvalidOperationException ex) { failed++; message ??= ex.Message; }
        }
        RefreshSharedFiles();
        int added = _shared.Items.Count - before;
        if (failed != 0)
            MessageBox.Show(this, $"已新增 {added} 個，另有 {failed} 個無法分享。\n\n{message}", Product,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        else Notify(added == 0 ? "已選檔案都在分享清單中。" : $"已新增 {added} 個檔案，在手機按「從電腦接收」即可下載。");
    }

    private void RefreshSharedFiles()
    {
        int position = _shared.SelectedIndex;
        _shared.BeginUpdate();
        _shared.Items.Clear();
        foreach (var item in _server.Shares.Snapshot()) _shared.Items.Add(item);
        if (_shared.Items.Count > 0) _shared.SelectedIndex = Math.Clamp(position, 0, _shared.Items.Count - 1);
        _shared.EndUpdate();
        UpdateState();
    }

    private void Revoke(bool all)
    {
        var selected = _shared.SelectedItem as SharedFile;
        if ((!all && selected is null) || !Running || _busy) return;
        if (_downloads > 0 && MessageBox.Show(this, "有手機正在下載。撤回會中斷相關下載，確定撤回嗎？",
            Product, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        if (all) _server.Shares.Clear();
        else _server.Shares.Remove(selected!.Id);
        RefreshSharedFiles();
        Notify("已撤回分享。原始檔案和已下載的檔案都會保留。");
    }

    private void DrawShare(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || _shared.Items[e.Index] is not SharedFile file) return;
        var r = e.Bounds;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var bg = new SolidBrush(selected ? _theme.Tint : _theme.Panel);
        e.Graphics.FillRectangle(bg, r);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(e.Graphics, file.Name, _shared.Font,
            new Rectangle(U(9), r.Top, r.Width - U(120), r.Height), _theme.Ink, flags);
        string size = file.Size >= 1L << 30 ? $"{file.Size / 1073741824d:0.##} GiB" :
            file.Size >= 1 << 20 ? $"{file.Size / 1048576d:0.##} MiB" :
            file.Size >= 1024 ? $"{file.Size / 1024d:0.#} KiB" : $"{file.Size} B";
        TextRenderer.DrawText(e.Graphics, size, _subtitle.Font,
            new Rectangle(r.Right - U(106), r.Top, U(96), r.Height), _theme.Muted, flags | TextFormatFlags.Right);
        e.DrawFocusRectangle();
    }
}
