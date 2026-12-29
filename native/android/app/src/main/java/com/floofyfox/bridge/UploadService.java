package com.floofyfox.bridge;

import android.Manifest;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.content.pm.ServiceInfo;
import android.os.Build;
import android.os.IBinder;
import android.os.PowerManager;
import android.os.SystemClock;

import java.util.concurrent.TimeUnit;

import static com.floofyfox.bridge.BridgeApp.Phase;

/** Single foreground job initiated exclusively from the visible Activity. */
public final class UploadService extends Service {
    private static final String CHANNEL = "transfers";
    private static final int PROGRESS = 101, RESULT = 102;
    private static final String CANCEL = "com.floofyfox.bridge.CANCEL";
    private BridgeApp app;
    private NotificationManager notifications;
    private BridgeClient.Batch current;
    private PowerManager.WakeLock wakeLock;
    private long updated;

    @Override public IBinder onBind(Intent intent) { return null; }

    @Override public void onCreate() {
        super.onCreate();
        app = (BridgeApp) getApplication();
        notifications = getSystemService(NotificationManager.class);
        notifications.createNotificationChannel(new NotificationChannel(
                CHANNEL, "檔案傳輸", NotificationManager.IMPORTANCE_LOW));
    }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent != null && CANCEL.equals(intent.getAction())) {
            if (current == null) stopSelf();
            else if (current.files.get(0).id.equals(intent.getStringExtra("job"))) app.cancel();
            return START_NOT_STICKY;
        }
        if (current != null) return START_NOT_STICKY;
        current = app.batch;
        if (current == null || app.client == null ||
                (app.phase != Phase.SENDING && app.phase != Phase.STOPPING)) {
            current = null;
            stopSelf();
            return START_NOT_STICKY;
        }
        BridgeClient.Batch batch = current;
        BridgeClient client = app.client;
        try {
            notifications.cancel(RESULT);
            Notification progress = notice("正在傳送到電腦", "正在確認進度…", true);
            if (Build.VERSION.SDK_INT >= 29) {
                startForeground(PROGRESS, progress, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC);
            } else startForeground(PROGRESS, progress);
            wakeLock = getSystemService(PowerManager.class)
                    .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "Bridge:Send");
            wakeLock.acquire(TimeUnit.HOURS.toMillis(6));
        } catch (RuntimeException e) {
            end(batch, new BridgeClient.Failure(0, "背景服務暫時不可用，請稍後重試。"));
            return START_NOT_STICKY;
        }
        app.worker.execute(() -> {
            Exception problem = null;
            try {
                client.upload(getContentResolver(), batch, (label, bytes) ->
                        app.ui.post(() -> report(batch, label, bytes)));
            } catch (Exception e) {
                problem = e;
                if (batch.cancelled) {
                    try { client.abandon(batch.files.get(batch.index)); } catch (Exception ignored) {}
                }
            }
            Exception result = problem;
            app.ui.post(() -> end(batch, result));
        });
        return START_NOT_STICKY;
    }

    private Notification notice(String title, String detail, boolean uploading) {
        int flags = PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE;
        Intent home = new Intent(this, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP);
        Notification.Builder builder = new Notification.Builder(this, CHANNEL)
                .setSmallIcon(R.drawable.ic_upload).setContentTitle(title).setContentText(detail)
                .setVisibility(Notification.VISIBILITY_PRIVATE)
                .setOnlyAlertOnce(true).setOngoing(uploading).setAutoCancel(!uploading)
                .setContentIntent(PendingIntent.getActivity(this, 0, home, flags));
        if (uploading) {
            Intent cancel = new Intent(this, UploadService.class).setAction(CANCEL)
                    .putExtra("job", current.files.get(0).id);
            PendingIntent action = PendingIntent.getService(this, 1, cancel, flags);
            builder.setProgress(100, app.percent(), current.total == 0)
                    .addAction(new Notification.Action.Builder(null, "取消", action).build());
        }
        return builder.build();
    }

    private void publish(int id, Notification notification) {
        if (Build.VERSION.SDK_INT < 33 || checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                == PackageManager.PERMISSION_GRANTED) {
            notifications.notify(id, notification);
        }
    }

    private void report(BridgeClient.Batch batch, String label, long bytes) {
        if (batch != current || app.phase != Phase.SENDING) return;
        if (bytes >= 0) app.confirmed = bytes;
        long now = SystemClock.elapsedRealtime();
        if (now - updated < 700 && bytes >= 0) return;
        updated = now;
        app.state(Phase.SENDING, label);
        publish(PROGRESS, notice("傳送中   " + app.percent() + "%", label, true));
    }

    private void end(BridgeClient.Batch batch, Exception failure) {
        if (batch != current) return;
        current = null;
        releasePower();
        stopForeground(STOP_FOREGROUND_REMOVE);
        stopSelf();
        String title;
        if (failure == null || batch.cancelled) {
            app.batch = null;
            app.confirmed = 0;
            title = failure == null ? "傳送完成" : "已取消";
            app.state(Phase.READY, failure == null ? "電腦已儲存 " + batch.files.size() + " 個檔案。"
                    : "已停止傳送。請在電腦確認已收到的檔案。");
        } else if (failure instanceof BridgeClient.Failure problem && problem.status == 401) {
            app.batch = null;
            app.client = null;
            title = "配對已失效";
            app.state(Phase.OFFLINE, "已完成 " + batch.index + " 個檔案。請重新配對，只選未完成的檔案。");
        } else {
            title = "傳輸中斷";
            app.state(Phase.RETRY, BridgeApp.describe(failure) + " 已完成 " + batch.index + " 個檔案。");
        }
        publish(RESULT, notice(title, app.detail, false));
    }

    private void releasePower() {
        if (wakeLock != null && wakeLock.isHeld()) wakeLock.release();
    }

    @Override public void onTimeout(int startId, int serviceType) {
        stopForSystem();
        stopForeground(STOP_FOREGROUND_REMOVE);
        stopSelf();
    }

    private void stopForSystem() {
        if (current != null) {
            current.cancel();
            current = null;
            app.batch = null;
            app.state(Phase.READY, "系統已停止背景服務。請先確認電腦收件紀錄，再選取未完成的檔案。");
        }
        releasePower();
    }

    @Override public void onDestroy() {
        stopForSystem();
        super.onDestroy();
    }
}
