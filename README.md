# <img src="IPhoneBridge.Windows/Assets/phone-bridge-preview.png" alt="" width="54" align="center"> iPhone Bridge

在同一個私人 Wi-Fi 下，讓 iPhone、Android 與 Windows 雙向傳檔。**電腦開啟接收，手機掃碼就能傳。** 支援拍照即傳、大型影片續傳、多台手機收件，以及文字和網址互傳。手機只要瀏覽器，無須安裝 App 或註冊帳號。

## 下載 v0.5.0

直接點選下方任一版本，或到 [GitHub 最新發行版](https://github.com/Teafox113/iphone-bridge/releases/latest) 查看更新內容與 SHA-256。一般使用者無須下載原始碼或自行建置。

| 版本 | 適合誰 | 如何開啟 |
| --- | --- | --- |
| [免安裝版 ZIP](https://github.com/Teafox113/iphone-bridge/releases/latest/download/IPhoneBridge-Portable-x64.zip) | 想直接使用，或偶爾才傳檔 | 完整解壓縮，雙擊 `IPhoneBridge.Windows.exe`。已內含 .NET 10 |
| [完整安裝版](https://github.com/Teafox113/iphone-bridge/releases/latest/download/IPhoneBridge-Setup-x64.exe) | 想從開始功能表啟動 | 執行安裝檔，內含 .NET 10 |
| [輕量安裝版](https://github.com/Teafox113/iphone-bridge/releases/latest/download/IPhoneBridge-Setup-x64-Light.exe) | 電腦已有 .NET 10 x64 | 安裝器會檢查 .NET Desktop Runtime 和 ASP.NET Core Runtime，缺少時提供[微軟下載頁](https://dotnet.microsoft.com/zh-tw/download/dotnet/10.0)及重新檢查按鈕 |
| [純網頁版 HTML](https://github.com/Teafox113/iphone-bridge/releases/latest/download/IPhoneBridge-Web.html) | 兩台裝置都只想開瀏覽器 | 兩邊都開啟這個檔案，交換邀請與回覆碼，核對一致後互傳 |
| [Android 測試版 APK](https://github.com/Teafox113/iphone-bridge/releases/latest/download/IPhoneBridge-Android-Test.apk) | 想在切換 App 後繼續上傳 | Android 8 以上，搭配 Windows 版使用。測試簽章可能改變，若無法更新請先移除舊測試版 |

前三項適用於 Windows x64。兩種安裝檔都使用 .NET Framework 4.8，安裝到目前 Windows 帳號。請先關閉舊程式，更新或切換安裝版本會沿用同一位置與捷徑。免安裝版獨立執行，與安裝版共用收件資料夾和風格偏好，詳見[免安裝版說明](packaging/README-Portable.txt)。

## 用 Windows 收件，手機掃一次就能傳

1. 手機和電腦連上同一個可信任的私人 Wi-Fi。電腦也可以用網路線接到同一路由器。
2. 在 Windows 的「收件資料夾」按「變更」選擇儲存位置。接著撥開「啟動接收」。若防火牆詢問，僅允許私人網路。
3. 用手機相機掃描 QR Code，建議在 iPhone Safari 或 Android Chrome 開啟。點電腦上的 QR Code 可以放大。也能在瀏覽器輸入畫面上的完整網址，再填入 8 位數連線碼。
4. 手機按「傳到電腦」，選「照片與影片」或「瀏覽檔案」，可分次加入和移除項目。按「傳送」後保持頁面在前景，直到顯示「電腦已儲存」。Windows 按「開啟資料夾」即可查看。
5. 連線後，QR Code 會自動收合。需要配對另一台手機時可按「顯示 QR」。用完請撥回「停止接收」，本次連線碼、配對、分享與續傳暫存會一併失效。

> 預設使用 **HTTP，內容未加密**。請只在可信任的私人網路使用，不要開放路由器連接埠轉發或公開 QR Code 和連線碼。傳送敏感內容前，請先[設定 HTTPS](docs/HTTPS.md)。開啟檔案前請確認來源。

### Windows 工作列與通知

傳檔時縮小視窗也能從工作列查看進度。多筆同時傳輸時會顯示進行中。整批收齊後，點一下通知就能開啟收件資料夾。短時間完成的傳輸會合併提醒，通知不列出檔名。可在「傳輸設定」取消勾選「傳輸完成時顯示 Windows 通知」。通知也受 Windows 通知設定與勿擾模式影響。

## 兩台都用瀏覽器

1. 兩邊先下載並用瀏覽器開啟[純網頁版](https://github.com/Teafox113/iphone-bridge/releases/latest/download/IPhoneBridge-Web.html)。第一台按「建立連線」，第二台用頁面裡的「掃描邀請」或「貼上配對碼」加入。
2. 第二台顯示回覆碼後，回到第一台掃描或貼上回覆碼。親自比對兩邊的核對碼，完全一致才各自確認。接著可互傳文字或逐檔接收。
3. 選「接收」後請到傳輸紀錄按「下載」，暫存總量上限 **64 MiB**。大檔需接收端支援「另存新檔」，才能直接寫入磁碟。傳送期間兩頁都要保持開啟。

這個版本使用 WebRTC 在區網直連，沒有公用配對或中繼服務。**請用兩個純網頁版互相配對**。Windows 的 QR 和 8 位數連線碼只用於連接 Windows 程式。若手機只能預覽 HTML、需要分段續傳或多台手機同時收件，請改用上面的 Windows 掃碼流程。詳見[網頁版操作與限制](browser/README.md)。

## 手機背景傳送

原生傳送器可把檔案傳給 Windows v0.5.0。請先在電腦開啟接收，再到手機 App 輸入電腦顯示的完整網址和 8 位數連線碼，或貼上含連線碼的完整 QR 網址。請保持 Wi-Fi 和電腦接收開啟。系統省電、切換網路或強制結束 App 都可能中斷傳送。

- **[Android 測試版](native/android/README.md)**　按「配對電腦」確認目的地，選檔後按「開始傳送」。可從通知查看進度、取消，並在原配對有效時分段續傳。日後改用正式版請先移除測試版。
- **[iOS 16 以上的原生專案](native/ios/README.md)**　每次一檔，先準備暫存副本，再交給系統安排背景上傳。失敗時可能需整檔重傳。目前已通過未簽署建置，尚無可直接安裝的 iOS 版本。iPhone 使用者可先用 Safari 掃碼傳檔。

## Windows 傳輸設定與裝置管理

| 功能 | 如何使用 |
| --- | --- |
| 自動分類 | Windows 右上角「傳輸設定」→「收件分類」。選擇收件日期、檔案類型或兩者並用，例如 `2026-08-12/照片/IMG_0108.HEIC`。日期以電腦完成收件的當地時間為準，類型依副檔名判斷。預設不分類，舊檔留在原處 |
| 文字與網址 | 手機選「文字互傳」，Windows 選「裝置與訊息」再選手機。手動傳送、複製，網址不會自動開啟。每台手機有獨立對話，每則最多 2,000 字元，電腦僅在記憶體保留最近 30 則 |
| 多台手機管理 | 展開 QR 讓下一台手機加入。在「裝置與訊息」對照手機顯示的裝置編號、最近活動與已收數量，可單獨解除配對。最多 32 個配對，最多同時 4 個上傳與 4 個下載 |
| 速度與剩餘時間 | 手機傳檔時顯示近期速度及預計剩餘時間。Windows 顯示接收或單筆下載的估算。同時多筆傳輸時請以各手機的進度為準。短檔可能在估算前就已完成 |
| 自動停收 | 「傳輸設定」→「自動停止接收」。預設手動，也能選一批收齊後 15 秒、閒置 10 或 30 分鐘。倒數顯示在 Windows 主畫面，接收中仍可改回手動 |
| HTTPS 加密 | 先關閉接收，在「傳輸設定」選 Windows 個人憑證或本機 PFX／P12，填入手機可連到的憑證主機名稱或 IP。手機必須信任該憑證。程式不儲存憑證密碼 |

「一批收齊」以手機上傳完成為準。傳輸中、待續傳或另一台尚有未完成的批次時不會自動停收。新配對、收發訊息、加入分享或繼續傳輸會重計時間，手機在背景輪詢狀態不會延長倒數。只用電腦傳檔給手機時，建議選閒置停收。

「在線」表示近期有活動或正在傳輸，手機休眠時可能暫時顯示離線。解除配對會中止該裝置的傳輸並清除其對話和暫存，已存好的檔案會保留。持有本次連線碼的人仍可重新配對，如需換碼請停止再重新啟動接收。**電腦分享的檔案開放給本次所有配對裝置，文字只送到指定的裝置。**

## 三種常用操作

| 想做什麼 | 操作 |
| --- | --- |
| 傳大型影片 | 手機選檔後傳送，單檔上限 **64 GiB**。超過 4 MiB 會自動分段，可按「暫停傳送」，再按「繼續傳送」 |
| 電腦傳給手機 | Windows 按「傳到手機」，選擇或拖入檔案，確認後在手機按「從電腦接收」→「下載」。若清單尚未更新，請按「重新整理」 |
| 手機拍照直接傳回電腦 | 手機按「拍照即傳」，拍好確認後只送這一張，原有待傳清單會保留。部分裝置會開啟選檔視窗，選定照片後也會立即傳送。想先預覽請用「照片與影片」 |

電腦每次最多分享 50 個一般檔案，所有本次配對的手機都能下載，包括後來才掃碼的手機。手機無法瀏覽電腦資料夾。分享期間原檔會維持唯讀，編輯前請先按「撤回選取」或「全部撤回」。撤回會中斷相關下載，原檔和已下載完成的副本都會保留。手機下載位置與進度請查看瀏覽器的下載項目。

## 介面與傳送進度

| Windows 接收進度 | 兩台手機與個別對話 | 收件與加密設定 |
| --- | --- | --- |
| ![v0.5.0 窄視窗的傳輸速度與時間](docs/screenshots/v050-transfer.png) | ![v0.5.0 深色裝置管理與訊息](docs/screenshots/v050-devices.png) | ![v0.5.0 GBA 風格的傳輸設定與通知](docs/screenshots/v050-settings.png) |

以上為 v0.5.0 使用模擬資料的 Windows 畫面。手機上的裝置編號可用來對照電腦清單。

![四款介面的像素試管水位與完成狀態示意](docs/transfer-themes.gif)

上圖為放大的動畫示意。開啟[離線互動預覽檔](docs/transfer-preview.html)可切換風格、拖曳進度與重播。若在 GitHub 頁面看到原始碼，請先下載該 HTML 檔再開啟。預覽不連線也不讀取檔案。

- 電腦與手機都有 01 清爽原生、02 深色工作台、03 暖白效率與 04 GBA 像素掌機。掃碼配對時會套用電腦當時選擇的風格，之後手機可自行切換。
- 試管水位表示整批進度。**電腦確認寫入最後一個檔案後，才顯示 100%。** 多台手機同時上傳時，Windows 顯示正在接收的數量，各手機顯示各自的進度。
- 「最近收到」保留本次開啟程式後最近 100 筆檔案。雙擊或按 Enter 可開啟常用媒體、PDF 與文字檔，其餘類型會在檔案總管中選取。按 Ctrl + Enter 可直接顯示位置。

<details>
<summary>查看 v0.1.x 的 Windows 與手機截圖（舊版）</summary>

### Windows 桌面

<img src="docs/screenshots/windows-clean.png" alt="Windows 桌面接收介面" width="580">

### 手機端四種皮膚

Windows 與手機網頁可切換相同的四款介面。

| 01 清爽原生 | 02 深色工作台 |
| --- | --- |
| <img src="docs/screenshots/mobile-clean.png" alt="清爽原生皮膚的手機傳輸頁面" width="320"> | <img src="docs/screenshots/mobile-studio.png" alt="深色工作台皮膚的手機傳輸頁面" width="320"> |
| 03 暖白效率 | 04 GBA 像素掌機 |
| <img src="docs/screenshots/mobile-warm.png" alt="暖白效率皮膚的手機傳輸頁面" width="320"> | <img src="docs/screenshots/mobile-gba.png" alt="GBA 像素皮膚的手機傳輸頁面" width="320"> |

</details>

## 常見問題

### 手機可以鎖屏或切換到其他 App 嗎？

傳送大檔建議留在原頁。瀏覽器可能暫停背景頁面，甚至回收分頁。一般區網 HTTP 網址無法啟用自動亮屏。若瀏覽器允許 [Screen Wake Lock](https://developer.mozilla.org/en-US/docs/Web/API/Screen_Wake_Lock_API)，網頁會在傳送時要求亮屏，完成或中斷後釋放。畫面會顯示實際狀態。

- iPhone 可暫時延長「設定 → 螢幕顯示與亮度 → 自動鎖定」。
- Android 可在設定搜尋「螢幕逾時」或「休眠」。傳完記得恢復原設定。
- Windows 會在接收檔案期間[要求系統避免自動睡眠](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-setthreadexecutionstate)。請避免手動睡眠或闔上筆電。

### 斷線或中途停止怎麼辦？

**請保留手機原分頁和同一次配對，保持 Windows 接收開啟。** 短暫斷線會自動重試最多三次。恢復 Wi-Fi 後也可按「繼續傳送」。大檔按每段 4 MiB 傳送，從電腦已確認的位置繼續。閒置 30 分鐘後會清除未完成的暫存，屆時該檔需重新傳送。

4 MiB 以下的檔案重試時會先查詢收件紀錄，如果已確認儲存就跳過。已成功的檔案會保留，重名檔案會加上序號。續傳目前適用於手機傳到電腦，反向下載由手機瀏覽器管理。

若重新整理、關閉分頁、重開接收，或電腦已切換網路，請先查看電腦的「最近收到」，重新掃碼並只選缺少的檔案。重新選檔視為新的傳送。手動移除待傳項目、解除配對或停止接收會清除對應的未完成暫存。

### 掃碼後找不到電腦？

確認手機和電腦能在同一網路互通。訪客 Wi-Fi、裝置隔離或選錯網卡都可能造成連線失敗。電腦有多張網卡時，停止接收後點選顯示 IP 的列，切換到與手機相通的網路，重新啟動並掃新碼。若原網卡或位址消失，程式會停止接收。

### 如何變更儲存位置？

先停止接收，再按「變更」。已接收的檔案會留在原處。設定儲存在 `%APPDATA%\floofyfox\Phone Bridge\settings.json`。免安裝版可在關閉程式後移除解壓縮的檔案，若選擇該處收件，請先移出收到的檔案。

## 開發進度

Windows 版採用 C#、WinForms、ASP.NET Core / Kestrel、QRCoder 和內嵌的[手機網頁](web/index.html)。[本機傳輸檢查](tools/TransferChecks/)涵蓋分塊重試、下載、收件分類、裝置隔離、自動停收、HTTPS 及原生上傳。另有[原生建置紀錄](https://github.com/Teafox113/iphone-bridge/actions/workflows/mobile.yml)與[網頁版第三方授權](browser/vendor/THIRD-PARTY-NOTICES.txt)。手機實機、跨裝置網頁直連與 Windows 安裝升級仍待完整驗證。Windows 執行檔尚未數位簽章。

可查看[後續功能評估](docs/ROADMAP.md)或[回報 Issue](https://github.com/Teafox113/iphone-bridge/issues)。附圖請遮住網址、QR Code、連線碼與私人檔名。

## 作者與授權

BY floofyfox · [MIT License](LICENSE)
