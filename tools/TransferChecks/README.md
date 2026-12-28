# 本機傳輸檢查

在 Windows x64 與 .NET 10 SDK 環境中從專案根目錄執行。下列指令僅供開發者驗證服務。

```powershell
dotnet run -c Release --project .\tools\TransferChecks\Transfers.csproj -- --large
```

服務只監聽 127.0.0.1，使用隨機連線碼和本次新建的暫存資料夾。預設涵蓋內嵌頁面、配對、分塊中斷與續傳、重試、大小限制、照片收件、中文下載、撤回與清理。加上 `--large` 會串流寫入 2 GiB 加 100 位元組的模擬檔案，跨過 32 位元有號整數的界線後核對 SHA-256。請預留至少 3 GiB 暫存空間。

正常結束時移除本次建立的測試資料。手機相機、瀏覽器下載操作、實際 Wi-Fi 連線與安裝體驗仍需在各平台上驗證。
