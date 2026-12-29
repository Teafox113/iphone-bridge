package com.floofyfox.bridge;

import java.net.URI;
import java.util.Locale;

/** Accept only addresses emitted by the Windows receiver. Never pass the fragment to HTTP. */
final class Endpoint {
    final String origin;
    final String code;

    private Endpoint(String origin, String code) {
        this.origin = origin;
        this.code = code;
    }

    static Endpoint parse(String address, String inputCode) {
        String source = address.trim();
        URI uri;
        String guidance = "請貼上 Windows 顯示的完整網址，包含 http:// 或 https:// 和連接埠。";
        try {
            uri = URI.create(source);
        } catch (IllegalArgumentException e) {
            throw new IllegalArgumentException(guidance);
        }
        String host = uri.getHost();
        boolean secure = "https".equalsIgnoreCase(uri.getScheme());
        if ((!secure && !"http".equalsIgnoreCase(uri.getScheme())) || host == null ||
                uri.getRawUserInfo() != null || uri.getRawQuery() != null ||
                !(uri.getRawPath().isEmpty() || "/".equals(uri.getRawPath())) ||
                uri.getPort() < 1 || uri.getPort() > 65535 || host.length() > 253 ||
                !host.matches("[A-Za-z0-9.-]+") || host.endsWith(".")) {
            throw new IllegalArgumentException(guidance);
        }
        if ((!secure || host.matches("[0-9.]+")) && !isPrivateIp(host)) {
            throw new IllegalArgumentException("請使用私人 Wi-Fi 上的電腦 IPv4。只有 HTTPS 可使用憑證對應的主機名稱。");
        }
        String code = inputCode.replace(" ", "");
        String fragment = uri.getRawFragment();
        if (fragment != null) {
            if (!fragment.matches("code=[0-9]{8}")) throw new IllegalArgumentException("QR 網址中的連線碼不正確。");
            if (!code.isEmpty() && !fragment.substring(5).equals(code)) {
                throw new IllegalArgumentException("貼上的連線碼與手動輸入不同，請核對後再配對。");
            }
            code = fragment.substring(5);
        }
        if (!code.matches("[0-9]{8}")) throw new IllegalArgumentException("請輸入電腦顯示的 8 位數連線碼。");
        String origin = (secure ? "https://" : "http://") + host.toLowerCase(Locale.ROOT) + ":" + uri.getPort();
        return new Endpoint(origin, code);
    }

    static boolean isPrivateIp(String host) {
        String[] octets = host.split("\\.", -1);
        if (octets.length != 4) return false;
        for (String octet : octets) {
            if (!octet.matches("0|[1-9][0-9]{0,2}") || Integer.parseInt(octet) > 255) return false;
        }
        int first = Integer.parseInt(octets[0]), second = Integer.parseInt(octets[1]);
        return first == 10 || (first == 172 && second >= 16 && second <= 31) || (first == 192 && second == 168);
    }
}
