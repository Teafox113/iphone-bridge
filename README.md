# iPhone Bridge

在同一個私人 Wi-Fi 下，讓 iPhone、Android 與 Windows 雙向傳檔。**電腦開啟接收，手機掃碼就能傳。** 支援拍照即傳、大型影片續傳，以及從電腦下載指定檔案。手機只要瀏覽器，無須安裝 App 或註冊帳號。

## 下載 Windows x64 版本

直接點選下方任一版本，或到 [GitHub 最新發行版](https://github.com/Teafox113/iphone-bridge/releases/latest) 查看更新內容與 SHA-256。一般使用者無須下載原始碼或自行建置。

| 版本 | 適合誰 | 如何開啟 |
| --- | --- | --- |
| [免安裝版 ZIP](https://github.com/Teafox113/iphone-bridge/releases/latest/download/IPhoneBridge-Portable-x64.zip) | 想直接使用，或偶爾才傳檔 | 完整解壓縮，雙擊 `IPhoneBridge.Windows.exe`。已內含 .NET 10 |
| [完整安裝版](https://github.com/Teafox113/iphone-bridge/releases/latest/download/IPhoneBridge-Setup-x64.exe) | 想從開始功能表啟動 | 執行安裝檔，內含 .NET 10 |
| [輕量安裝版](https://github.com/Teafox113/iphone-bridge/releases/latest/download/IPhoneBridge-Setup-x64-Light.exe) | 電腦已有 .NET 10 x64 | 安裝器會檢查 .NET Desktop Runtime 和 ASP.NET Core Runtime，缺少時提供[微軟下載頁](https://dotnet.microsoft.com/zh-tw/download/dotnet/10.0)及重新檢查按鈕 |

兩種安裝檔都使用 .NET Framework 4.8，安裝到目前 Windows 帳號。請先關閉舊程式，更新或切換安裝版本會沿用同一位置與捷徑。免安裝版獨立執行，與安裝版共用收件資料夾和風格偏好，詳見[免安裝版說明](packaging/README-Portable.txt)。

## 第一次傳檔

1. 手機和電腦連上同一個可信任的私人 Wi-Fi。電腦也可以用網路線接到同一路由器。
2. 在 Windows 的「收件資料夾」按「變更」選擇儲存位置。接著撥開「啟動接收」。若防火牆詢問，僅允許私人網路。
3. 用手機相機掃描 QR Code，建議在 iPhone Safari 或 Android Chrome 開啟。點電腦上的 QR Code 可以放大。也能在瀏覽器輸入畫面上的完整網址，再填入 8 位數連線碼。
4. 手機按「傳到電腦」，選「照片與影片」或「瀏覽檔案」，可分次加入和移除項目。按「傳送」後保持頁面在前景，直到顯示「電腦已儲存」。Windows 按「開啟資料夾」即可查看。
5. 連線後，QR Code 會自動收合。需要配對另一台手機時可按「顯示 QR」。用完請撥回「停止接收」，本次連線碼、配對、分享與續傳暫存會一併失效。

> 區網傳輸採用 **HTTP，內容未加密**。請只在可信任的私人網路使用，不要開放路由器連接埠轉發或公開 QR Code 和連線碼。本次所有已配對的裝置都能上傳檔案及下載電腦分享中的項目。開啟檔案前請確認來源。

## 三種常用操作

| 想做什麼 | 操作 |
| --- | --- |
| 傳大型影片 | 手機選檔後傳送，單檔上限 **64 GiB**。超過 4 MiB 會自動分段，可按「暫停傳送」，再按「繼續傳送」 |
| 電腦傳給手機 | Windows 按「傳到手機」，選擇或拖入檔案，確認後在手機按「從電腦接收」→「下載」。若清單尚未更新，請按「重新整理」 |
| 手機拍照直接傳回電腦 | 手機按「拍照即傳」，拍好確認後只送這一張，原有待傳清單會保留。部分裝置會開啟選檔視窗，選定照片後也會立即傳送。想先預覽請用「照片與影片」 |

電腦每次最多分享 50 個一般檔案，所有本次配對的手機都能下載，包括後來才掃碼的手機。手機無法瀏覽電腦資料夾。分享期間原檔會維持唯讀，編輯前請先按「撤回選取」或「全部撤回」。撤回會中斷相關下載，原檔和已下載完成的副本都會保留。手機下載位置與進度請查看瀏覽器的下載項目。

## 介面與傳送進度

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

v0.3.0 採用 C#、WinForms、ASP.NET Core / Kestrel、QRCoder 和內嵌的[手機網頁](web/index.html)。[本機傳輸檢查](tools/TransferChecks/)涵蓋分塊重試、下載與收件保護。iPhone、Android 實機與 Windows 安裝升級仍待完整驗證，執行檔尚未數位簽章。

可查看[後續功能評估](docs/ROADMAP.md)或[回報 Issue](https://github.com/Teafox113/iphone-bridge/issues)。附圖請遮住網址、QR Code、連線碼與私人檔名。

## 作者與授權

BY floofyfox · [MIT License](LICENSE)
