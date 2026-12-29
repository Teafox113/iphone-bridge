# iPhone Bridge 背景傳送器

這是 iOS／iPadOS 16 以上的原生傳送器原始碼，配合 Windows 版 v0.5.0 以上使用。一般掃碼傳檔可直接使用手機網頁。此目錄提供給開發者進行簽署與實機驗證，尚未提供 App Store 或 TestFlight 版本。

## 傳送檔案

1. iPhone、iPad 和 Windows 連到同一個可信任的私人網路。開啟 Windows 接收，傳送大型檔案時建議先選擇手動停收。
2. 在原生 App 填入完整網址和 8 位數連線碼，或將包含 `#code=…` 的 QR 網址貼到網址欄。請核對電腦位址，再按「連接電腦」。第一次連線請允許存取區域網路。
3. 選擇「照片與影片」或「瀏覽檔案」。每次一個檔案，單檔上限 64 GiB。若檔案尚在雲端，請先下載至裝置。
4. 準備上傳副本時請保持前景。確認電腦和檔名後按「傳送到電腦」。畫面顯示已交給 iOS 後才能切換 App 或鎖屏。請保持私人 Wi-Fi 和電腦接收開啟。
5. 回到 App 查看進度，以 Windows 回覆的實際檔名與大小確認收件。傳送中可取消，原始檔和電腦已存好的檔案不會被刪除。

## 背景傳輸的限制

- 系統會決定背景排程及何時喚醒 App。Wi-Fi 中斷、裝置重啟或從多工畫面強制結束 App 都可能停止工作。原生傳送器不要求螢幕常亮，不使用持續定位或背景音訊。
- 上傳使用系統管理的檔案式背景請求。會先在 App 容器寫入一份不參與備份的暫存副本，iOS 也可能需要額外磁碟空間。讀寫以 1 MiB 為單位進行。成功、取消或移除後會清理待傳副本。意外終止後的孤立副本會在下次正常啟動時清理。
- 失敗後，若同一次配對仍有效，按「確認收件並重試」會先查詢收件回條。已存好的檔案會跳過，尚未存好時由檔案開頭重傳。需分段續傳時可用手機網頁。若重啟 App 後配對已清除，請先查看電腦收件紀錄再決定是否重新傳送。
- App 不另存配對碼或工作階段金鑰。已排程的請求及其授權標頭由 iOS 管理。電腦關閉接收或撤銷配對後，未完成的工作可能失效。

## 連線安全

HTTP 未加密，僅接受 Windows 顯示的私人 IPv4 位址和本機測試位址。HTTPS 也能使用主機名稱，建立連線及送出前會確認名稱只解析到私人 IPv4 位址。憑證必須通過系統驗證。請參考 [HTTPS 設定](../../docs/HTTPS.md)。

前景配對與查詢會拒絕重新導向，背景請求則由 [iOS 自動跟隨重新導向](https://developer.apple.com/documentation/foundation/downloading-files-in-the-background)。App 會比對最終回覆與原始網址，這個檢查發生在傳輸後，無法事先阻擋背景轉送。務必使用自己管理的接收端，傳送敏感內容請用可信任的 HTTPS，避免使用會重新導向的代理、入口網站或公用 Wi-Fi。區網權限及 [ATS](https://developer.apple.com/documentation/bundleresources/information-property-list/nsapptransportsecurity/nsallowslocalnetworking) 設定列於 [Info.plist](IPhoneBridge/Info.plist)。

## 開發者驗證

在安裝 iOS SDK 的 Mac 上用 Xcode 16 或更新版本開啟 [IPhoneBridge.xcodeproj](IPhoneBridge.xcodeproj)，使用共用方案 `IPhoneBridge`。不需外部程式庫。模擬器編譯指令如下。

```sh
xcodebuild -project IPhoneBridge.xcodeproj -scheme IPhoneBridge \
  -configuration Release -destination 'generic/platform=iOS Simulator' \
  CODE_SIGNING_ALLOWED=NO build
```

安裝到實體裝置需在 Signing & Capabilities 選擇自己的開發團隊和可簽署的 Bundle ID。請在實機離開除錯器後測試鎖屏、網路中斷、重試、取消、撤銷配對和完成通知回呼，並在 Windows 端比對收件大小及內容。模擬器編譯無法驗證背景排程與實機網路權限。
