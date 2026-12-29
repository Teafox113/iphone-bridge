import Foundation
import Darwin

struct BridgeError: LocalizedError {
    let errorDescription: String?
    init(_ message: String) { errorDescription = message }
}

struct Pairing: Decodable {
    let token: String
    let computer: String
    let device: String
}

struct Receipt: Decodable {
    let name: String
    let size: Int64
}

struct Endpoint {
    let address: URL
    let code: String

    init(address raw: String, code digits: String) throws {
        let invalid = BridgeError("請貼上電腦顯示的完整私人網路網址，包含 http:// 或 https:// 和連接埠。")
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard var parts = URLComponents(string: trimmed),
              let scheme = parts.scheme?.lowercased(), ["http", "https"].contains(scheme),
              let host = parts.host?.lowercased(), !host.isEmpty, host.count <= 253,
              let port = parts.port, (1...65535).contains(port),
              parts.user == nil, parts.password == nil, parts.query == nil,
              parts.path == "/" || parts.path.isEmpty,
              host.utf8.allSatisfy({ (48...57).contains($0) || (97...122).contains($0) || $0 == 45 || $0 == 46 })
        else { throw invalid }

        // Plain HTTP uses only the exact dotted-quad addresses shown by Windows.
        let numeric = host.allSatisfy { $0.isNumber || $0 == "." }
        if numeric {
            let octets = host.split(separator: ".", omittingEmptySubsequences: false).compactMap { UInt8($0) }
            guard octets.count == 4, octets.map({ String($0) }).joined(separator: ".") == host,
                  Self.privateAddress(octets) else { throw invalid }
        } else if scheme != "https" || !host.contains(".") {
            throw invalid
        }

        var code = digits.filter { !$0.isWhitespace }
        if let fragment = parts.fragment {
            guard fragment.hasPrefix("code=") else { throw invalid }
            let supplied = String(fragment.dropFirst(5))
            guard code.isEmpty || supplied == code else {
                throw BridgeError("網址中的連線碼與輸入的數字不同，請重新確認。")
            }
            code = supplied
        }
        guard code.utf8.count == 8 && code.utf8.allSatisfy({ (48...57).contains($0) }) else {
            throw BridgeError("請輸入電腦顯示的 8 位數連線碼。")
        }
        parts.fragment = nil
        parts.path = "/"
        parts.scheme = scheme
        parts.host = host
        guard let url = parts.url else { throw invalid }
        self.address = url
        self.code = code
    }

    private static func privateAddress(_ ip: [UInt8]) -> Bool {
        ip[0] == 10 || (ip[0] == 172 && (16...31).contains(ip[1])) ||
        (ip[0] == 192 && ip[1] == 168) || ip == [127, 0, 0, 1]
    }

    static func checkNetwork(_ address: URL) async throws {
        guard let host = address.host else { throw BridgeError("無法讀取主機名稱。") }
        if host.allSatisfy({ $0.isNumber || $0 == "." }) { return }
        let local = await Task.detached(priority: .userInitiated) { () -> Bool in
            var head: UnsafeMutablePointer<addrinfo>?
            guard getaddrinfo(host, nil, nil, &head) == 0, let first = head else { return false }
            defer { freeaddrinfo(first) }
            var next = head
            while let node = next {
                guard node.pointee.ai_family == AF_INET, let socket = node.pointee.ai_addr else { return false }
                let ip = socket.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { $0.pointee.sin_addr.s_addr }
                guard privateAddress(withUnsafeBytes(of: ip) { Array($0) }) else { return false }
                next = node.pointee.ai_next
            }
            return true
        }.value
        guard local else { throw BridgeError("此主機須只解析至同一私人網路的 IPv4 位址。") }
    }
}

// Interactive requests and the initial pairing must never follow redirects.
private final class DirectRequests: NSObject, URLSessionTaskDelegate {
    func urlSession(_ session: URLSession, task: URLSessionTask,
                    willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest,
                    completionHandler: @escaping (URLRequest?) -> Void) {
        completionHandler(nil)
    }
}

struct BridgeAPI {
    let address: URL
    let peer: Pairing

    private static let session: URLSession = {
        let settings = URLSessionConfiguration.ephemeral
        settings.allowsCellularAccess = false
        settings.urlCredentialStorage = nil
        settings.httpCookieStorage = nil
        settings.urlCache = nil
        settings.timeoutIntervalForRequest = 15
        return URLSession(configuration: settings, delegate: DirectRequests(), delegateQueue: nil)
    }()

    static func connect(_ endpoint: Endpoint, device: String) async throws -> BridgeAPI {
        try await Endpoint.checkNetwork(endpoint.address)
        var request = URLRequest(url: endpoint.address.appendingPathComponent("api/connect"))
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue("Bridge/0.5 (\(device))", forHTTPHeaderField: "User-Agent")
        request.httpBody = try JSONEncoder().encode(["code": endpoint.code])
        let (data, reply) = try await session.data(for: request)
        try validate(reply, expected: request.url)
        let pair = try JSONDecoder().decode(Pairing.self, from: data)
        guard pair.token.count == 64, pair.token.allSatisfy(\.isHexDigit) else {
            throw BridgeError("收到無效的配對回覆。")
        }
        return BridgeAPI(address: endpoint.address, peer: pair)
    }

    private func request(_ path: String, method: String) -> URLRequest {
        var request = URLRequest(url: address.appendingPathComponent(path))
        request.httpMethod = method
        request.setValue("Bearer " + peer.token, forHTTPHeaderField: "Authorization")
        request.allowsCellularAccess = false
        return request
    }

    func upload(_ file: StagedFile) -> URLRequest {
        var upload = request("api/upload", method: "POST")
        upload.setValue("1", forHTTPHeaderField: "X-Native-Upload")
        upload.setValue(file.id, forHTTPHeaderField: "X-Transfer-Id")
        upload.setValue(String(file.size), forHTTPHeaderField: "X-File-Size")
        upload.setValue("multipart/form-data; boundary=\(file.boundary)", forHTTPHeaderField: "Content-Type")
        // One file per transfer. Without the optional batch headers the receiver
        // defaults to index 1 of 1 and a cancellation leaves no pending batch.
        return upload
    }

    func receipt(_ file: StagedFile) async throws -> Receipt? {
        var request = request("api/receipt", method: "GET")
        request.setValue(file.id, forHTTPHeaderField: "X-Transfer-Id")
        let (data, reply) = try await Self.session.data(for: request)
        if (reply as? HTTPURLResponse)?.statusCode == 204 { return nil }
        try Self.validate(reply, expected: request.url)
        return try JSONDecoder().decode(Receipt.self, from: data)
    }

    func disconnect() async throws {
        try await Endpoint.checkNetwork(address)
        let request = request("api/disconnect", method: "POST")
        let (_, response) = try await Self.session.data(for: request)
        try Self.validate(response, expected: request.url)
    }

    static func validate(_ response: URLResponse?, expected: URL?) throws {
        guard let http = response as? HTTPURLResponse, let expected, http.url == expected else {
            throw BridgeError("電腦未直接回覆原網址，請在電腦確認收件狀態。")
        }
        switch http.statusCode {
        case 200, 204: return
        case 401: throw BridgeError("連線碼不正確或配對已失效。請重新配對。")
        case 403: throw BridgeError("請檢查連線網址及 Windows 收件資料夾的寫入權限。")
        case 409: throw BridgeError("電腦正在確認此檔案，請稍後重試。")
        case 413: throw BridgeError("超過接收上限，請確認電腦使用 v0.5.0 或更新版本。")
        case 429: throw BridgeError("電腦忙碌中，請稍後重試。")
        case 507: throw BridgeError("電腦的儲存空間不足。")
        default: throw BridgeError("電腦未能處理這次要求（HTTP \(http.statusCode)）。")
        }
    }
}
