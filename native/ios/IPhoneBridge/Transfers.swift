import Foundation
import SwiftUI
import PhotosUI

// Delegate callbacks are serialized on the main queue. The system owns the
// background task, including its request, across suspension and system relaunch.
@MainActor
final class Transfers: NSObject, ObservableObject, URLSessionDataDelegate {
    static let shared = Transfers()
    static let identifier = (Bundle.main.bundleIdentifier ?? "app.floofyfox.iphonebridge") + ".background-upload"

    @Published private(set) var api: BridgeAPI?
    @Published private(set) var file: StagedFile?
    @Published private(set) var progress: Double = 0
    @Published private(set) var busy = true
    @Published private(set) var uploading = false
    @Published private(set) var staging = false
    @Published private(set) var readyToRetry = false
    @Published private(set) var notice = "正在確認背景工作…"
    @Published private(set) var failed = false
    @Published private(set) var saved = ""

    private var completion: (() -> Void)?
    private var active: URLSessionTask?
    private var preparation: Task<Void, Never>?
    private var started = false
    private var replies: [Int: Data] = [:]
    private var reconciling = true
    private var completedTasks: Set<Int> = []

    private lazy var background: URLSession = {
        let settings = URLSessionConfiguration.background(withIdentifier: Self.identifier)
        settings.sessionSendsLaunchEvents = true
        settings.isDiscretionary = false
        settings.allowsCellularAccess = false
        settings.urlCredentialStorage = nil
        settings.httpCookieStorage = nil
        settings.urlCache = nil
        settings.timeoutIntervalForResource = 24 * 60 * 60
        return URLSession(configuration: settings, delegate: self, delegateQueue: .main)
    }()

    func start() {
        guard !started else { return }
        started = true
        Task {
            let tasks = await background.allTasks
            let pending = tasks.filter { !completedTasks.contains($0.taskIdentifier) }
            if let task = pending.first {
                active = task
                file = Self.stagedFile(for: task)
                busy = true
                uploading = true
                notice = "已接回背景傳輸，請保持 Wi-Fi 連線。"
                if task.state == .suspended { task.resume() }
            } else if completedTasks.isEmpty {
                busy = false
                notice = "在電腦開啟接收，讓兩台裝置連上同一個私人 Wi-Fi。"
            }
            // Keep staged files for tasks whose completion events are still pending.
            let ids = Set(tasks.compactMap { Self.stagedFile(for: $0)?.id })
            if UIApplication.shared.applicationState != .background {
                StagedFile.prune(except: ids)
            }
            reconciling = false
            completedTasks.removeAll()
        }
    }

    func resumeEvents(_ callback: @escaping () -> Void) {
        completion = callback
        start()
    }

    nonisolated func urlSessionDidFinishEvents(forBackgroundURLSession session: URLSession) {
        DispatchQueue.main.async {
            let callback = self.completion
            self.completion = nil
            callback?()
        }
    }

    func pair(_ address: String, _ code: String) async {
        guard !busy && api == nil else { return }
        busy = true
        failed = false
        notice = "正在確認電腦…"
        defer { busy = false }
        do {
            let endpoint = try Endpoint(address: address, code: code)
            let device = UIDevice.current.userInterfaceIdiom == .pad ? "iPad" : "iPhone"
            api = try await BridgeAPI.connect(endpoint, device: device)
            saved = ""
            notice = "已配對。請選取一個檔案，確認後再傳送。"
        } catch { report(error) }
    }

    func disconnect() async {
        guard !busy, let api else { return }
        discard()
        busy = true
        defer { busy = false }
        self.api = nil
        saved = ""
        do {
            try await api.disconnect()
            notice = "已解除配對。"
        } catch {
            failed = true
            notice = "已清除本機配對。未能通知電腦，可在 Windows 手動解除配對。"
        }
    }

    func prepareDocument(_ url: URL) {
        prepare {
            let work = Task.detached(priority: .userInitiated) { try StagedFile.stage(url) }
            return try await withTaskCancellationHandler(operation: { try await work.value },
                                                         onCancel: { work.cancel() })
        }
    }

    func prepareMedia(_ item: PhotosPickerItem) {
        prepare {
            guard let selected = try await item.loadTransferable(type: PickedMedia.self) else {
                throw BridgeError("無法讀取這個項目。可先儲存至「檔案」，再重新選取。")
            }
            return selected.file
        }
    }

    private func prepare(_ operation: @escaping () async throws -> StagedFile) {
        guard !busy, api != nil, file == nil else { return }
        staging = true
        busy = true
        failed = false
        saved = ""
        notice = "正在準備上傳副本，請先保持 App 開啟。"
        preparation = Task {
            defer { staging = false; busy = false; preparation = nil }
            do {
                let item = try await operation()
                if Task.isCancelled {
                    item.remove()
                    throw CancellationError()
                }
                file = item
                progress = 0
                notice = "準備完成。請確認要傳送的檔案與電腦。"
            } catch {
                if Task.isCancelled { notice = "已停止準備。" }
                else { report(error) }
            }
        }
    }

    func discard() {
        guard !busy else { return }
        file?.remove()
        file = nil
        readyToRetry = false
        progress = 0
        failed = false
        notice = "請選擇檔案。"
    }

    func send() async {
        guard !busy, let file, let api else { return }
        busy = true
        failed = false
        notice = "正在確認連線…"
        do {
            try await Endpoint.checkNetwork(api.address)
            // Refuse to queue a body for an obsolete pairing or an already
            // committed transfer. A lost success response never duplicates a file.
            if let receipt = try await api.receipt(file) {
                try finish(receipt, file: file)
                busy = false
                return
            }
            let task = background.uploadTask(with: api.upload(file), fromFile: file.body)
            task.taskDescription = file.id
            active = task
            uploading = true
            progress = 0
            readyToRetry = false
            notice = "已交給 iOS，可切換 App 或鎖定螢幕。請保持 Wi-Fi 連線。"
            task.resume()
        } catch {
            busy = false
            readyToRetry = true
            report(error)
        }
    }

    func cancel() {
        preparation?.cancel()
        if let active {
            notice = "正在取消，請稍候…"
            active.cancel()
        }
    }

    func report(_ error: Error) {
        failed = true
        if error is DecodingError {
            notice = "無法確認回覆，請檢查 Windows 版本和收件紀錄。"
        } else if let error = error as? URLError {
            switch error.code {
            case .cancelled: notice = "已取消傳送。若電腦已收件，檔案會保留。"
            case .serverCertificateUntrusted, .serverCertificateHasBadDate, .serverCertificateHasUnknownRoot,
                 .serverCertificateNotYetValid, .secureConnectionFailed:
                notice = "無法建立安全連線，請確認 Windows 憑證與主機名稱。"
            default: notice = "無法連線。請檢查 Wi-Fi、區域網路權限及電腦接收狀態。"
            }
        } else if let error = error as? BridgeError {
            notice = error.localizedDescription
        } else {
            notice = "無法準備檔案，請確認已下載原檔且裝置空間足夠。"
        }
    }

    private static func stagedFile(for task: URLSessionTask) -> StagedFile? {
        guard let id = task.taskDescription ?? task.originalRequest?.value(forHTTPHeaderField: "X-Transfer-Id")
        else { return nil }
        return StagedFile.load(id)
    }

    private func finish(_ receipt: Receipt, file: StagedFile) throws {
        guard !receipt.name.isEmpty && receipt.size == file.size else {
            throw BridgeError("收件回條與原檔不符，請在電腦確認檔案。")
        }
        saved = receipt.name
        progress = 1
        failed = false
        notice = api == nil ? "背景傳送已完成。再次傳送前請重新配對。" : "電腦已儲存檔案。"
        file.remove()
        self.file = nil
        readyToRetry = false
    }

    nonisolated func urlSession(_ session: URLSession, task: URLSessionTask, didSendBodyData bytesSent: Int64,
                                totalBytesSent sent: Int64, totalBytesExpectedToSend total: Int64) {
        DispatchQueue.main.async {
            guard self.active?.taskIdentifier == task.taskIdentifier, total > 0 else { return }
            self.progress = min(Double(sent) / Double(total), 0.99)
        }
    }

    nonisolated func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
        DispatchQueue.main.async {
            let id = dataTask.taskIdentifier
            if (self.replies[id]?.count ?? 0) + data.count <= 16384 {
                self.replies[id, default: Data()].append(data)
            } else { dataTask.cancel() }
        }
    }

    nonisolated func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        DispatchQueue.main.async {
            let id = task.taskIdentifier
            let data = self.replies.removeValue(forKey: id) ?? Data()
            if self.reconciling { self.completedTasks.insert(id) }
            let staged = Self.stagedFile(for: task) ?? self.file
            self.active = nil
            self.busy = false
            self.uploading = false
            do {
                if let error { throw error }
                try BridgeAPI.validate(task.response, expected: task.originalRequest?.url)
                guard let staged else { throw BridgeError("請到 Windows 確認收件紀錄。") }
                try self.finish(JSONDecoder().decode(Receipt.self, from: data), file: staged)
            } catch {
                self.report(error)
                if self.api == nil || (error as? URLError)?.code == .cancelled {
                    staged?.remove()
                    self.file = nil
                    self.readyToRetry = false
                } else {
                    self.file = staged
                    self.readyToRetry = true
                }
            }
        }
    }
}
