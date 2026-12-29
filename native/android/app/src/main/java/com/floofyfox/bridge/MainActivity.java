package com.floofyfox.bridge;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.app.NotificationManager;
import android.content.ClipData;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.text.InputFilter;
import android.text.InputType;
import android.text.format.Formatter;
import android.view.Gravity;
import android.view.View;
import android.view.WindowManager;
import android.widget.Button;
import android.widget.EditText;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.Set;

import static com.floofyfox.bridge.BridgeApp.Phase;

public final class MainActivity extends Activity {
    private static final int REQUEST_FILES = 1, REQUEST_NOTIFICATIONS = 2;
    private static final int PAGE = 0xfff1f5fb, PANEL = 0xffffffff, INK = 0xff142749,
            MUTED = 0xff526682, ACCENT = 0xff285dea, TINT = 0xffe8efff, GOOD = 0xff0b7157;
    private BridgeApp model;
    private LinearLayout pairing, transfer;
    private EditText address, code;
    private Button connect, disconnect, pick, send, cancel;
    private TextView destination, summary, names, status, notice, badge;
    private ProgressBar progress;
    private BridgeClient.Batch displayed;
    private boolean waitingForPermission;

    @Override protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        model = (BridgeApp) getApplication();
        waitingForPermission = saved != null && saved.getBoolean("pendingPermission");
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_SECURE);
        getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR);
        getWindow().setStatusBarColor(PAGE);
        ScrollView scroll = new ScrollView(this);
        scroll.setFitsSystemWindows(true);
        scroll.setBackgroundColor(PAGE);
        LinearLayout page = new LinearLayout(this);
        page.setOrientation(LinearLayout.VERTICAL);
        page.setPadding(dp(18), dp(22), dp(18), dp(24));
        scroll.addView(page);
        setContentView(scroll);

        LinearLayout heading = row(page);
        ImageView logo = new ImageView(this);
        logo.setImageResource(R.drawable.bridge_icon);
        heading.addView(logo, dp(40), dp(40));
        TextView brand = text(heading, "iPhone Bridge", 21, INK, true);
        brand.setPadding(dp(10), 0, dp(6), 0);
        brand.setLayoutParams(new LinearLayout.LayoutParams(0, -2, 1));
        badge = text(heading, "", 12, GOOD, true);
        badge.setBackground(box(0xffdef6ec, 13));
        badge.setPadding(dp(10), dp(6), dp(10), dp(6));
        text(page, "手機傳到 Windows   ·   Wi-Fi 背景傳輸", 14, MUTED, false);

        pairing = card(page);
        text(pairing, "連接電腦", 20, INK, true);
        text(pairing, "連上與電腦相同的私人 Wi-Fi。貼上相機掃描的 QR 完整網址，或輸入網址與連線碼。", 14, MUTED, false);
        address = input(pairing, "電腦網址", "http://192.168.1.10:50000/",
                InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI, 350);
        address.setText(model.address);
        code = input(pairing, "連線碼", "QR 網址已含連線碼時可留空",
                InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_VARIATION_PASSWORD, 8);
        connect = button(pairing, "配對電腦", true, v -> pair());

        transfer = card(page);
        text(transfer, "傳送到", 13, MUTED, true);
        destination = text(transfer, "", 20, INK, true);
        disconnect = button(transfer, "解除配對", false, v -> model.disconnect());
        summary = text(transfer, "", 16, INK, true);
        names = text(transfer, "", 14, MUTED, false);
        pick = button(transfer, "選取照片、影片或檔案", false, v -> choose());
        progress = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        progress.setProgressTintList(ColorStateList.valueOf(ACCENT));
        progress.setMax(100);
        transfer.addView(progress, -1, dp(27));
        send = button(transfer, "開始傳送", true, v -> begin());
        cancel = button(transfer, "清空清單", false, v -> confirmCancel());

        status = text(page, "", 15, INK, true);
        status.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        notice = text(page, "", 13, MUTED, false);
        TextView footer = text(page, "BY floofyfox", 13, MUTED, true);
        footer.setGravity(Gravity.CENTER);
        footer.setPadding(0, dp(24), 0, 0);
    }

    @Override protected void onStart() {
        super.onStart();
        model.observe(this::render);
    }

    @Override protected void onStop() {
        model.observe(null);
        super.onStop();
    }

    @Override protected void onSaveInstanceState(Bundle state) {
        state.putBoolean("pendingPermission", waitingForPermission);
        super.onSaveInstanceState(state);
    }

    private void pair() {
        try {
            Endpoint endpoint = Endpoint.parse(address.getText().toString(), code.getText().toString());
            String safety = endpoint.origin.startsWith("http://") ?
                    "HTTP 不會加密傳輸內容，僅限可信任的私人網路。" : "HTTPS 將使用系統的憑證信任設定。";
            new AlertDialog.Builder(this).setTitle("確認是這台電腦？")
                    .setMessage(endpoint.origin + "\n\n" + safety + "請對照 Windows 顯示的網址。")
                    .setPositiveButton("配對", (dialog, which) -> {
                        address.setText(endpoint.origin);
                        code.setText("");
                        model.pair(endpoint);
                    }).setNegativeButton("取消", null).show();
        } catch (IllegalArgumentException e) {
            status.setText(e.getMessage());
        }
    }

    private void choose() {
        Intent open = new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
                .setType("*/*").putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true)
                .putExtra(Intent.EXTRA_LOCAL_ONLY, true).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        startActivityForResult(open, REQUEST_FILES);
    }

    @Override protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode != REQUEST_FILES || resultCode != RESULT_OK || data == null) return;
        Set<Uri> selected = new LinkedHashSet<>();
        if (data.getData() != null) selected.add(data.getData());
        ClipData all = data.getClipData();
        if (all != null) {
            for (int i = 0; i < all.getItemCount(); i++) {
                Uri item = all.getItemAt(i).getUri();
                if (item != null) selected.add(item);
            }
        }
        if (selected.isEmpty()) return;
        if (selected.size() > 500) {
            Toast.makeText(this, "每批最多 500 個檔案，請分批選取。", Toast.LENGTH_LONG).show();
            return;
        }
        model.select(new ArrayList<>(selected));
    }

    private void begin() {
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                != PackageManager.PERMISSION_GRANTED && !waitingForPermission) {
            waitingForPermission = true;
            requestPermissions(new String[] { Manifest.permission.POST_NOTIFICATIONS }, REQUEST_NOTIFICATIONS);
        } else if (!waitingForPermission) startBatch();
    }

    @Override public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(requestCode, permissions, results);
        if (requestCode == REQUEST_NOTIFICATIONS && waitingForPermission) {
            waitingForPermission = false;
            startBatch();
        }
    }

    private void startBatch() {
        if (!getSystemService(NotificationManager.class).areNotificationsEnabled()) {
            Toast.makeText(this, "通知未開啟，請回到 App 查看或取消傳送。", Toast.LENGTH_LONG).show();
        }
        model.begin(new Intent(this, UploadService.class));
    }

    private void confirmCancel() {
        if (model.phase == Phase.READY) {
            model.cancel();
            return;
        }
        new AlertDialog.Builder(this).setTitle("取消這批傳送？")
                .setMessage("未完成的檔案需重新傳送，電腦已收到的檔案會保留。")
                .setNegativeButton("返回", null).setPositiveButton("取消傳送", (d, w) -> model.cancel()).show();
    }

    private void render() {
        boolean paired = model.client != null;
        boolean ready = model.phase == Phase.READY;
        boolean retry = model.phase == Phase.RETRY;
        boolean active = model.phase == Phase.SENDING || model.phase == Phase.STOPPING;
        BridgeClient.Batch batch = model.batch;
        pairing.setVisibility(paired ? View.GONE : View.VISIBLE);
        transfer.setVisibility(paired ? View.VISIBLE : View.GONE);
        badge.setText(active ? "傳輸中" : retry ? "待重試" : paired ? "已配對" : "待配對");
        badge.setTextColor(paired && !retry ? GOOD : MUTED);
        status.setText(model.detail);
        notice.setText(paired ? "開始傳送後，可切換 App 或關閉螢幕。請保持 Wi-Fi 連線、電腦接收開啟。強制停止 App 會中斷傳送。"
                : "HTTP 未加密。傳送敏感內容前，請在 Windows 啟用 HTTPS。連線碼只用於本次配對。");
        connect.setEnabled(model.phase == Phase.OFFLINE);
        address.setEnabled(connect.isEnabled());
        code.setEnabled(connect.isEnabled());
        if (!paired) return;
        destination.setText(model.client.computer + "\n" + model.client.origin);
        disconnect.setEnabled(ready);
        pick.setEnabled(ready);
        pick.setText(batch == null ? "選取照片、影片或檔案" : "重新選取");
        pick.setVisibility(active || retry ? View.GONE : View.VISIBLE);
        send.setVisibility(batch == null || active ? View.GONE : View.VISIBLE);
        send.setEnabled(ready || retry);
        send.setText(retry ? "繼續傳送" : "開始傳送");
        progress.setVisibility(active || retry ? View.VISIBLE : View.GONE);
        progress.setProgress(model.percent());
        cancel.setVisibility(batch == null ? View.GONE : View.VISIBLE);
        cancel.setText(active || retry ? "取消傳送" : "清空清單");
        cancel.setEnabled(ready || retry || model.phase == Phase.SENDING);
        if (batch == null) {
            summary.setText("尚未選擇檔案");
            names.setText("");
        } else {
            summary.setText(batch.files.size() + " 個檔案   ·   " + Formatter.formatFileSize(this, batch.total)
                    + (active || retry ? "   ·   " + model.percent() + "%" : ""));
            if (displayed != batch) {
                StringBuilder list = new StringBuilder();
                for (int i = 0; i < Math.min(3, batch.files.size()); i++) {
                    if (i > 0) list.append('\n');
                    list.append(batch.files.get(i).name);
                }
                if (batch.files.size() > 3) list.append("\n另有 ").append(batch.files.size() - 3).append(" 個檔案");
                names.setText(list);
            }
        }
        displayed = batch;
    }

    private int dp(int n) { return Math.round(n * getResources().getDisplayMetrics().density); }

    private GradientDrawable box(int color, int radius) {
        GradientDrawable background = new GradientDrawable();
        background.setCornerRadius(dp(radius));
        background.setColor(color);
        return background;
    }

    private LinearLayout row(LinearLayout parent) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        parent.addView(row, -1, -2);
        return row;
    }

    private LinearLayout card(LinearLayout parent) {
        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setBackground(box(PANEL, 20));
        card.setPadding(dp(18), dp(14), dp(18), dp(20));
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(-1, -2);
        params.setMargins(0, dp(18), 0, dp(10));
        parent.addView(card, params);
        return card;
    }

    private TextView text(LinearLayout parent, String value, int size, int color, boolean bold) {
        TextView view = new TextView(this);
        view.setText(value);
        view.setTextSize(size);
        view.setTextColor(color);
        view.setLineSpacing(0, 1.15f);
        view.setPadding(0, dp(6), 0, dp(5));
        if (bold) view.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        parent.addView(view, -2, -2);
        return view;
    }

    private EditText input(LinearLayout parent, String label, String hint, int type, int max) {
        text(parent, label, 14, INK, true);
        EditText field = new EditText(this);
        field.setInputType(type);
        field.setHint(hint);
        field.setTextSize(15);
        field.setTextColor(INK);
        field.setHintTextColor(MUTED);
        field.setSingleLine();
        field.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS);
        field.setFilters(new InputFilter[] { new InputFilter.LengthFilter(max) });
        field.setSaveEnabled(false);
        field.setBackground(box(PAGE, 12));
        field.setPadding(dp(14), dp(13), dp(14), dp(13));
        parent.addView(field, -1, -2);
        return field;
    }

    private Button button(LinearLayout parent, String title, boolean primary, View.OnClickListener action) {
        Button button = new Button(this);
        button.setText(title);
        button.setTextSize(16);
        button.setAllCaps(false);
        button.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        button.setBackgroundTintList(new ColorStateList(new int[][] {
                new int[] { -android.R.attr.state_enabled }, new int[] { android.R.attr.state_pressed }, new int[] {}
        }, new int[] { PAGE, primary ? 0xff1745bc : 0xffcfdeff, primary ? ACCENT : TINT }));
        button.setTextColor(new ColorStateList(new int[][] { new int[] { -android.R.attr.state_enabled }, new int[] {} },
                new int[] { MUTED, primary ? Color.WHITE : ACCENT }));
        button.setOnClickListener(action);
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(-1, -2);
        params.topMargin = dp(8);
        parent.addView(button, params);
        return button;
    }
}
