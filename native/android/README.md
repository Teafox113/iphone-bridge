# iPhone Bridge 測試版 · Android

適用 Android 8.0 以上。這個原生傳送器可在使用者切換 App 或關閉螢幕後，繼續把指定的照片、影片和檔案傳到 **Windows 版 iPhone Bridge**。若只需前景傳檔、收取電腦檔案或文字互傳，仍可直接使用原本的手機網頁。純網頁版電腦接收器使用另一種配對方式。

## 使用方式

1. 在 Windows 開啟接收。讓 Android 手機的預設網路連上相同的私人 Wi-Fi。
2. 在 Android App 貼上相機掃描後複製的完整 QR 網址（含 `#code=` 片段），或手動輸入電腦顯示的完整網址和 8 位數連線碼。若相機已開啟瀏覽器，網址列可能已移除連線碼，此時請手動輸入。
3. 按「配對電腦」，核對電腦的主機名稱或 IP、連接埠及傳輸方式，確認後再配對。HTTP 沒有加密，敏感內容請先在 Windows [設定 HTTPS](../../docs/HTTPS.md)。
4. 按「選取照片、影片或檔案」，透過系統檔案選擇器選取手機上的檔案。每批最多 500 個，單檔上限 64 GiB。確認清單後按「開始傳送」。
5. Android 13 以上可允許通知，在通知欄查看進度及取消。即使拒絕通知，仍可在 App 內查看與取消。傳送期間請讓電腦保持接收和 Wi-Fi 連線。
6. 完成後在電腦檢查「最近收到」，回到 App 按「解除配對」，或在電腦停止接收。

## 中斷與隱私

- 由使用者點按後啟動 Android 的 [dataSync 前景服務](https://developer.android.com/develop/background-work/services/fgs/service-types)，上傳時保持 CPU 運作，無須讓螢幕常亮。收到電腦的儲存回條後才標示完成。
- 非空檔案按 4 MiB 分段傳送，遇到短暫連線問題最多自動重試三次。配對、原檔及原本的 Wi-Fi 連線仍有效時，可在同一次執行中按「繼續傳送」。電腦閒置 30 分鐘後會清除未完成暫存，屆時需從該檔開頭重送。
- 取消時會嘗試通知電腦清除未完成的部分，保留已收到的檔案。若手機更換網路、配對失效或 App 被強制關閉，請先核對收件清單，重新配對後只選漏傳的項目。
- 系統省電策略、網路中斷或 Android 的[前景服務時限](https://developer.android.com/develop/background-work/services/fgs/timeout)都可能中止傳送。Android 15 以上的背景資料同步服務在 24 小時內合計最多執行 6 小時。暫不支援重開機後自動恢復。
- 網址必須含連接埠。HTTP 限制為私人網段 IPv4。HTTPS 可輸入私人 IP 或解析至私人 IPv4 的主機名稱，使用 Android 系統的憑證驗證。連線限定於配對時的 Wi-Fi，拒絕重新導向。VPN、訪客隔離網路及只有 IPv6 的網路可能無法使用。
- App 使用[系統選檔](https://developer.android.com/training/data-storage/shared/documents-files)，不要求相機或整個相簿的存取權，配對憑證與上傳佇列只放在記憶體。若來源是雲端或未提供檔案大小，請先儲存到手機再選取。

## 開發者建置

使用 JDK 17、Gradle 8.9、Android Gradle Plugin 8.7.3、Android SDK Platform 35 及 Build Tools 35.0.0。安裝 Android SDK 後，設定 `ANDROID_HOME` 或在本目錄的 `local.properties` 指定 `sdk.dir`。可用 Android Studio 開啟此目錄，或在此目錄執行下列指令。

```sh
gradle --no-daemon :app:assembleDebug
```

輸出在 `app/build/outputs/apk/debug/app-debug.apk`。測試版使用 `com.floofyfox.bridge.test`，可與正式版 `com.floofyfox.bridge` 並存。測試金鑰可能隨建置環境改變，若 Android 拒絕覆蓋安裝，請先確認收件完成，再移除舊測試版後重裝。正式發佈須另以發行金鑰簽署，請勿將簽章金鑰提交至 Git。

## 實機檢查項目

- 分別驗證完整 QR 網址、手動輸入、錯誤連線碼與不受信任的 HTTPS 憑證。
- 測試零位元檔、中文檔名、相同檔名與超過 4 MiB 的影片，同步確認 Windows 進度及收件內容。
- 傳輸中切到桌面、鎖屏、從通知開啟 App、短暫斷線後重試，並從通知取消。確認傳送結束後前景服務與通知已停止或更新。
- 驗證拒絕通知、電腦撤銷配對、切換不同 Wi-Fi 及強制停止 App 的中斷提示與復原步驟。
