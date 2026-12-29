import SwiftUI
import PhotosUI
import UniformTypeIdentifiers

@main
@MainActor
struct BridgeApp: App {
    @UIApplicationDelegateAdaptor(AppDelegate.self) private var delegate
    var body: some Scene {
        WindowGroup {
            TransferView(model: Transfers.shared)
        }
    }
}

@MainActor
final class AppDelegate: NSObject, UIApplicationDelegate {
    func application(_ application: UIApplication,
                     didFinishLaunchingWithOptions launchOptions: [UIApplication.LaunchOptionsKey: Any]? = nil) -> Bool {
        Transfers.shared.start()
        return true
    }

    func application(_ application: UIApplication, handleEventsForBackgroundURLSession identifier: String,
                     completionHandler: @escaping () -> Void) {
        guard identifier == Transfers.identifier else { completionHandler(); return }
        Transfers.shared.resumeEvents(completionHandler)
    }
}

@MainActor
struct TransferView: View {
    @ObservedObject var model: Transfers
    @State private var address = ""
    @State private var code = ""
    @State private var pickingFile = false
    @State private var selected: PhotosPickerItem?
    @State private var confirmRemoval = false
    @Environment(\.scenePhase) private var phase

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 20) {
                    HStack(spacing: 12) {
                        Image(systemName: model.uploading ? "arrow.up.circle.fill" : "wifi")
                            .font(.title2.bold())
                            .foregroundStyle(.white)
                            .frame(width: 48, height: 48)
                            .background(LinearGradient(colors: [.blue, .indigo], startPoint: .topLeading,
                                                       endPoint: .bottomTrailing), in: RoundedRectangle(cornerRadius: 14))
                        VStack(alignment: .leading, spacing: 3) {
                            Text(model.api?.peer.computer ?? (model.uploading ? "背景傳輸" : "連接 Windows"))
                                .font(.title3.bold()).lineLimit(2)
                            Text(model.api?.peer.device ?? "同一個私人 Wi-Fi")
                                .font(.subheadline).foregroundStyle(.secondary)
                        }
                    }
                    if let api = model.api {
                        HStack(alignment: .top) {
                            Label(api.address.scheme == "https" ? "HTTPS 加密" : "HTTP 未加密",
                                  systemImage: api.address.scheme == "https" ? "lock.fill" : "lock.open")
                            Spacer()
                            Button("解除配對", role: .destructive) {
                                if model.file != nil { confirmRemoval = true }
                                else { Task { await model.disconnect() } }
                            }
                            .disabled(model.busy)
                        }
                        .font(.subheadline)
                        .confirmationDialog("解除配對並移除待傳副本？", isPresented: $confirmRemoval) {
                            Button("解除配對", role: .destructive) { Task { await model.disconnect() } }
                            Button("取消", role: .cancel) {}
                        }
                    }
                    if !model.saved.isEmpty {
                        Label(model.saved, systemImage: "checkmark.circle.fill")
                            .font(.headline).foregroundStyle(.green).lineLimit(3)
                    }
                    if model.uploading || model.file != nil {
                        transferCard
                    } else if model.api != nil {
                        pickerCard
                    } else {
                        pairCard
                    }
                    HStack(alignment: .top, spacing: 10) {
                        if model.busy && !model.uploading { ProgressView().controlSize(.small) }
                        else { Image(systemName: model.failed ? "exclamationmark.circle.fill" : "info.circle") }
                        Text(model.notice).fixedSize(horizontal: false, vertical: true)
                    }
                    .font(.subheadline).foregroundColor(model.failed ? .orange : .secondary)
                    .accessibilityElement(children: .combine)
                    if model.staging {
                        Button("停止準備", role: .cancel) { model.cancel() }
                    }
                    Text("BY floofyfox")
                        .font(.caption.monospaced().weight(.medium)).foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity).padding(.top, 16)
                }
                .padding(20)
                .frame(maxWidth: 540)
                .frame(maxWidth: .infinity)
            }
            .scrollDismissesKeyboard(.interactively)
            .background(Color(uiColor: .systemGroupedBackground))
            .navigationTitle("iPhone Bridge")
        }
        .privacySensitive()
        .overlay {
            if phase != .active {
                ZStack {
                    Color(uiColor: .systemGroupedBackground).ignoresSafeArea()
                    Label("iPhone Bridge", systemImage: "lock.fill").font(.headline)
                }
            }
        }
    }

    private var pairCard: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("配對電腦").font(.headline)
            TextField("http://192.168.1.10:12345/", text: $address)
                .keyboardType(.URL).textInputAutocapitalization(.never).autocorrectionDisabled()
                .accessibilityLabel("電腦網址或完整 QR Code 網址")
            SecureField("8 位連線碼", text: $code)
                .textContentType(.oneTimeCode).keyboardType(.numberPad)
            Text("輸入電腦上的完整網址和連線碼，或貼上含連線碼的 QR Code 網址。HTTP 未加密，請確認這是你信任的電腦。")
                .font(.footnote).foregroundStyle(.secondary)
            Button {
                let entry = address
                let digits = code
                if let marker = address.firstIndex(of: "#") { address = String(address[..<marker]) }
                code = ""
                Task { await model.pair(entry, digits) }
            } label: {
                Label("連接電腦", systemImage: "link").frame(maxWidth: .infinity)
            }
            .buttonStyle(.borderedProminent).controlSize(.large).disabled(address.isEmpty)
        }
        .textFieldStyle(.roundedBorder)
        .card()
        .disabled(model.busy)
    }

    private var pickerCard: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("傳到電腦").font(.headline)
            PhotosPicker(selection: $selected, matching: .any(of: [.images, .videos]),
                         preferredItemEncoding: .current) {
                Label("照片與影片", systemImage: "photo.on.rectangle").frame(maxWidth: .infinity)
            }
            .onChange(of: selected) { item in
                if let item { selected = nil; model.prepareMedia(item) }
            }
            Button { pickingFile = true } label: {
                Label("瀏覽檔案", systemImage: "folder").frame(maxWidth: .infinity)
            }
            .fileImporter(isPresented: $pickingFile, allowedContentTypes: [.data]) { result in
                do { model.prepareDocument(try result.get()) }
                catch { model.report(error) }
            }
            Text("每次一個檔案，最大 64 GiB。手機需有足夠空間準備上傳副本。")
                .font(.footnote).foregroundStyle(.secondary)
        }
        .buttonStyle(.bordered).controlSize(.large)
        .disabled(model.busy)
        .card()
    }

    private var transferCard: some View {
        VStack(alignment: .leading, spacing: 14) {
            if let file = model.file {
                Label(file.name, systemImage: "doc.fill").font(.headline).lineLimit(3)
                Text(ByteCountFormatter.string(fromByteCount: file.size, countStyle: .file))
                    .font(.subheadline).foregroundStyle(.secondary)
            }
            if model.uploading {
                ProgressView(value: model.progress).tint(.blue)
                HStack {
                    Text(model.progress, format: .percent.precision(.fractionLength(0)))
                        .font(.title2.bold()).monospacedDigit()
                    Spacer()
                    Button("取消傳送", role: .destructive) { model.cancel() }
                }
            } else {
                Button { Task { await model.send() } } label: {
                    Label(model.readyToRetry ? "確認收件並重試" : "傳送到電腦", systemImage: "arrow.up.circle.fill")
                        .frame(maxWidth: .infinity)
                }
                .buttonStyle(.borderedProminent).controlSize(.large)
                .disabled(model.busy)
                Button("移除待傳副本", role: .destructive) { model.discard() }.disabled(model.busy)
            }
            Text("傳送中請勿從多工畫面強制關閉 App。若網路中斷，可能需要從頭再傳。")
                .font(.footnote).foregroundStyle(.secondary)
        }
        .card()
    }
}

private extension View {
    func card() -> some View {
        padding(18).frame(maxWidth: .infinity, alignment: .leading)
            .background(Color(uiColor: .secondarySystemGroupedBackground),
                        in: RoundedRectangle(cornerRadius: 20, style: .continuous))
    }
}
