package com.floofyfox.bridge;

import android.app.Application;
import android.content.Intent;
import android.net.Uri;
import android.os.Handler;
import android.os.Looper;

import org.json.JSONException;

import java.io.IOException;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

import javax.net.ssl.SSLException;

/** UI state survives Activity recreation. No pairing code, token or URI is stored on disk. */
public final class BridgeApp extends Application {
    enum Phase { OFFLINE, PAIRING, READY, READING, SENDING, STOPPING, RETRY }
    final Handler ui = new Handler(Looper.getMainLooper());
    final ExecutorService worker = Executors.newSingleThreadExecutor();
    private Runnable observer;
    Phase phase = Phase.OFFLINE;
    String detail = "請先在 Windows 開啟接收。";
    String address = "";
    BridgeClient client;
    BridgeClient.Batch batch;
    long confirmed;

    void observe(Runnable view) {
        observer = view;
        if (view != null) view.run();
    }

    void state(Phase next, String message) {
        phase = next;
        detail = message;
        if (observer != null) observer.run();
    }

    void pair(Endpoint endpoint) {
        if (phase != Phase.OFFLINE) return;
        address = endpoint.origin;
        state(Phase.PAIRING, "正在配對…");
        worker.execute(() -> {
            try {
                BridgeClient paired = BridgeClient.pair(this, endpoint);
                ui.post(() -> {
                    client = paired;
                    state(Phase.READY, "已連線。請選擇要送到電腦的檔案。");
                });
            } catch (Exception e) {
                ui.post(() -> state(Phase.OFFLINE, describe(e)));
            }
        });
    }

    void disconnect() {
        if (phase != Phase.READY) return;
        BridgeClient old = client;
        client = null;
        batch = null;
        confirmed = 0;
        state(Phase.OFFLINE, "本機已解除配對。");
        worker.execute(() -> {
            try { old.disconnect(); } catch (Exception ignored) { /* The PC may already be offline. */ }
        });
    }

    void select(List<Uri> uris) {
        if (phase != Phase.READY) return;
        state(Phase.READING, "正在讀取檔案資訊…");
        worker.execute(() -> {
            try {
                List<Source> files = new ArrayList<>();
                for (Uri uri : uris) files.add(new Source(getContentResolver(), uri));
                ui.post(() -> {
                    batch = new BridgeClient.Batch(Collections.unmodifiableList(files));
                    confirmed = 0;
                    state(Phase.READY, "確認電腦與清單後，按「開始傳送」。");
                });
            } catch (Exception e) {
                ui.post(() -> state(Phase.READY, e instanceof IllegalArgumentException && e.getMessage() != null
                        ? e.getMessage() : "讀取失敗。請確認檔案仍可開啟，然後重新選取。"));
            }
        });
    }

    void begin(Intent service) {
        if (batch == null || client == null || !(phase == Phase.READY || phase == Phase.RETRY)) return;
        Phase previous = phase;
        batch.cancelled = false;
        state(Phase.SENDING, "正在啟動背景傳輸…");
        try {
            startForegroundService(service);
        } catch (RuntimeException e) {
            state(previous, "無法啟動背景服務。請在 App 開啟時再試一次。");
        }
    }

    void cancel() {
        if (batch == null) return;
        if (phase == Phase.SENDING) {
            state(Phase.STOPPING, "正在取消傳輸…");
            batch.cancel();
        } else if (phase == Phase.RETRY || phase == Phase.READY) {
            BridgeClient.Batch previous = batch;
            BridgeClient receiver = client;
            if (phase == Phase.RETRY) {
                worker.execute(() -> {
                    try { receiver.abandon(previous.files.get(previous.index)); } catch (Exception ignored) {}
                });
            }
            batch = null;
            confirmed = 0;
            state(Phase.READY, "已清空清單。已收到的檔案留在電腦中。");
        }
    }

    int percent() {
        if (batch == null || batch.total == 0) return 0;
        return (int) Math.min(99, confirmed * 100 / batch.total);
    }

    static String describe(Exception e) {
        if (e instanceof BridgeClient.Failure) return e.getMessage();
        if (e instanceof SSLException) return "憑證或 HTTPS 連線無法驗證，請檢查電腦主機名稱與憑證。";
        if (e instanceof JSONException) return "電腦回應格式不符。請確認網址和接收程式版本。";
        if (e instanceof IOException) return "傳輸中斷。請確認私人 Wi-Fi、電腦接收開關與檔案狀態。";
        return "無法讀取原始檔案，請重新選取並確認手機上的存取權限。";
    }
}
