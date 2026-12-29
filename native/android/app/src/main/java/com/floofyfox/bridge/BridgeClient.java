package com.floofyfox.bridge;

import android.content.ContentResolver;
import android.content.Context;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.Uri;

import org.json.JSONException;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.InetAddress;
import java.net.Proxy;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.List;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.ScheduledFuture;
import java.util.concurrent.TimeUnit;

import javax.net.ssl.SSLException;

/** One foreground pairing. Never serialize the session key or place it in a URI. */
final class BridgeClient {
    private static final int CHUNK = 4 * 1024 * 1024;
    private static final ScheduledExecutorService GUARD = Executors.newSingleThreadScheduledExecutor();
    private final ConnectivityManager manager;
    private final Network wifi;
    final String origin;
    private String token;
    String computer;

    interface Listener {
        void update(String status, long confirmed);
    }

    static final class Failure extends IOException {
        final int status;
        Failure(int status, String detail) {
            super(detail);
            this.status = status;
        }
    }

    private BridgeClient(Context context, Endpoint endpoint) {
        manager = context.getSystemService(ConnectivityManager.class);
        wifi = manager.getActiveNetwork();
        origin = endpoint.origin;
    }

    static BridgeClient pair(Context context, Endpoint endpoint) throws IOException, JSONException {
        BridgeClient client = new BridgeClient(context, endpoint);
        byte[] body = new JSONObject().put("code", endpoint.code).toString().getBytes(StandardCharsets.UTF_8);
        JSONObject result = client.request("POST", "/api/connect", null, body, "application/json", null, 0);
        client.token = result.getString("token");
        if (!client.token.matches("[A-Fa-f0-9]{64}")) throw new JSONException("token");
        client.computer = result.getString("computer");
        return client;
    }

    void disconnect() throws IOException, JSONException {
        request("POST", "/api/disconnect", null, new byte[0], null, null, 0);
    }

    void abandon(Source current) throws IOException, JSONException {
        try {
            if (current != null && current.size != 0) {
                request("DELETE", "/api/resume", current, null, null, null, 0);
            }
        } finally {
            request("DELETE", "/api/batch", null, null, null, null, 0);
        }
    }

    static final class Batch {
        final List<Source> files;
        final long total;
        int index;
        long saved;
        volatile boolean cancelled;
        volatile HttpURLConnection active;

        Batch(List<Source> files) {
            this.files = files;
            long size = 0;
            for (Source file : files) size += file.size;
            total = size;
        }

        void cancel() {
            cancelled = true;
            HttpURLConnection request = active;
            if (request != null) GUARD.execute(request::disconnect);
        }

        void check() throws IOException {
            if (cancelled || Thread.currentThread().isInterrupted()) throw new IOException();
        }
    }

    void upload(ContentResolver resolver, Batch batch, Listener listener) throws IOException, JSONException {
        for (; batch.index < batch.files.size(); batch.index++) {
            Source file = batch.files.get(batch.index);
            String status = (batch.index + 1) + " / " + batch.files.size() + "   " + file.name;
            int retries = 0;
            while (true) {
                batch.check();
                try {
                    if (file.size == 0) {
                        emptyFile(resolver, batch, file);
                    } else {
                        byte[] metadata = new JSONObject().put("name", file.name).put("size", file.size)
                                .put("lastModified", file.modified).toString().getBytes(StandardCharsets.UTF_8);
                        JSONObject state = request("POST", "/api/resume", file, metadata,
                                "application/json", batch, 0);
                        long offset = state.getLong("offset");
                        if (state.optBoolean("complete")) {
                            if (offset != file.size) throw new JSONException("size");
                            break;
                        }
                        if (offset < 0 || offset % CHUNK != 0 || offset >= file.size ||
                                state.getInt("chunkSize") != CHUNK) throw new JSONException("offset");
                        listener.update(status, batch.saved + offset);
                        try (InputStream stream = file.open(resolver, offset)) {
                            while (offset < file.size) {
                                batch.check();
                                int length = (int) Math.min(CHUNK, file.size - offset);
                                JSONObject block = request("POST", "/api/chunk", file, stream,
                                        "application/octet-stream", batch, offset);
                                offset += length;
                                if (block.getLong("offset") != offset ||
                                        block.optBoolean("complete") != (offset == file.size)) {
                                    throw new JSONException("receipt");
                                }
                                retries = 0;
                                listener.update(status, batch.saved + offset);
                            }
                        }
                    }
                    break;
                } catch (IOException failure) {
                    batch.check();
                    if (failure instanceof SSLException || failure instanceof Failure remote &&
                            remote.status != 409 && remote.status != 429 && remote.status != 503) throw failure;
                    if (++retries > 3) throw failure;
                    listener.update("重新確認接收位置   " + retries + " / 3", -1);
                    try {
                        Thread.sleep(1000L << (retries - 1));
                    } catch (InterruptedException interrupted) {
                        Thread.currentThread().interrupt();
                        throw new IOException();
                    }
                }
            }
            batch.saved += file.size;
            listener.update(status, batch.saved);
        }
    }

    // The chunk endpoint accepts sizes > 0. Send an empty multipart part with its stable ID instead.
    private void emptyFile(ContentResolver resolver, Batch batch, Source file) throws IOException, JSONException {
        try (InputStream stream = file.open(resolver, 0)) {
            if (stream.read() != -1) throw new IOException();
        }
        String boundary = "bridge-" + file.id;
        String name = Uri.encode(file.name);
        String content = "--" + boundary + "\r\nContent-Disposition: form-data; name=\"file\"; " +
                "filename=\"empty\"; filename*=UTF-8''" + name + "\r\n\r\n\r\n--" + boundary + "--\r\n";
        JSONObject result = request("POST", "/api/upload", file, content.getBytes(StandardCharsets.UTF_8),
                "multipart/form-data; boundary=" + boundary, batch, 0);
        if (result.getLong("size") != 0) throw new JSONException("size");
    }

    private HttpURLConnection connect(String path) throws IOException {
        NetworkCapabilities caps = wifi == null ? null : manager.getNetworkCapabilities(wifi);
        if (caps == null || !wifi.equals(manager.getActiveNetwork()) ||
                !caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) ||
                !caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)) {
            throw new Failure(0, "請連回原本的私人 Wi-Fi。若網路已變更，請重新配對。");
        }
        URL url = new URL(origin + path);
        if (!Endpoint.isPrivateIp(url.getHost())) {
            InetAddress[] addresses = wifi.getAllByName(url.getHost());
            if (addresses.length == 0) throw new IOException();
            for (InetAddress ip : addresses) {
                if (!Endpoint.isPrivateIp(ip.getHostAddress())) {
                    throw new Failure(0, "電腦的主機名稱必須指向私人網路 IPv4。");
                }
            }
        }
        HttpURLConnection http = (HttpURLConnection) wifi.openConnection(url, Proxy.NO_PROXY);
        http.setInstanceFollowRedirects(false);
        http.setUseCaches(false);
        http.setConnectTimeout(8000);
        http.setReadTimeout(20000);
        http.setRequestProperty("User-Agent", "Bridge/0.5 Android");
        http.setRequestProperty("Accept", "application/json");
        if (token != null) http.setRequestProperty("X-Session-Key", token);
        return http;
    }

    private JSONObject request(String method, String path, Source file, Object body, String type,
                               Batch batch, long offset) throws IOException, JSONException {
        HttpURLConnection http = connect(path);
        if (batch != null) batch.active = http;
        ScheduledFuture<?> guard = GUARD.schedule(http::disconnect, 90, TimeUnit.SECONDS);
        try {
            if (batch != null) batch.check();
            http.setRequestMethod(method);
            if (type != null) http.setRequestProperty("Content-Type", type);
            if (file != null) http.setRequestProperty("X-Transfer-Id", file.id);
            if (batch != null) {
                http.setRequestProperty("X-File-Size", Long.toString(file.size));
                http.setRequestProperty("X-Batch-Index", Integer.toString(batch.index + 1));
                http.setRequestProperty("X-Batch-Count", Integer.toString(batch.files.size()));
                http.setRequestProperty("X-Batch-Bytes", Long.toString(batch.total));
                http.setRequestProperty("X-Batch-Sent", Long.toString(batch.saved));
            }
            if (body != null) {
                http.setDoOutput(true);
                if (body instanceof byte[] data) {
                    http.setFixedLengthStreamingMode(data.length);
                    try (OutputStream output = http.getOutputStream()) { output.write(data); }
                } else {
                    int length = (int) Math.min(CHUNK, file.size - offset);
                    http.setRequestProperty("X-File-Offset", Long.toString(offset));
                    http.setFixedLengthStreamingMode(length);
                    try (OutputStream output = http.getOutputStream()) {
                        streamBlock((InputStream) body, output, length, batch, offset + length == file.size);
                    }
                }
            }
            int status = http.getResponseCode();
            if (status == 204) return new JSONObject();
            if (status != 200) {
                String reason = switch (status) {
                    case 401 -> token == null ? "連線碼不正確，請確認電腦上的 8 位數字。" : "配對已失效，請重新配對。";
                    case 409 -> "電腦仍在處理這個檔案，請稍候再試。";
                    case 429 -> "電腦連線或傳輸次數過多，請等一分鐘再試。";
                    case 507 -> "電腦的可用空間不足。";
                    default -> "電腦未接受傳送，請確認接收設定（HTTP " + status + "）。";
                };
                throw new Failure(status, reason);
            }
            try (InputStream input = http.getInputStream(); ByteArrayOutputStream response = new ByteArrayOutputStream()) {
                byte[] bytes = new byte[4096];
                int n;
                while ((n = input.read(bytes)) != -1) {
                    if (response.size() + n > 16384) throw new JSONException("response");
                    response.write(bytes, 0, n);
                }
                return new JSONObject(response.toString("UTF-8"));
            }
        } finally {
            guard.cancel(false);
            http.disconnect();
            if (batch != null) batch.active = null;
        }
    }

    private static void streamBlock(InputStream stream, OutputStream output, int length, Batch batch, boolean last)
            throws IOException {
        byte[] buffer = new byte[65536];
        while (length > 0) {
            batch.check();
            int count = stream.read(buffer, 0, Math.min(length, buffer.length));
            if (count < 1) throw new IOException();
            length -= count;
            if (last && length == 0 && stream.read() != -1) throw new IOException();
            output.write(buffer, 0, count);
        }
    }
}
