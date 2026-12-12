# ssoproxymgr 管理介面

這個專案提供 SSO Proxy 後台管理介面，支援 Reverse Proxy 設定（儲存至資料庫並發佈到 `ssoproxy`）、公告欄管理、站停業種設定與線上 Token 管理，並在進入管理頁面前要求登入驗證。

## 功能

### 管理介面登入驗證

- 帳密設定在 `appsettings.json` 指定登入帳密

### Reverse Proxy 設定
- 讀取DB中目前 Reverse Proxy 的設定，並顯示於管理介面
- 調整後將新的設定更新到 SQL Server，並發佈到 `ssoproxy` 以更新 YARP runtime config

### 公告欄管理
- 新增、編輯、刪除公告欄內容
- 公告欄內容將顯示於管理介面的右上角

### 站停業種設定
- 設定暫停服務業種

### Token 管理
- 預設列出目前所有線上有效的 `idno` 清單，每頁 100 筆並支援分頁切換
- 支援依 `idno` 關鍵字進行查詢（不區分大小寫）
- 可檢視單一 `idno` 底下的有效 Token 明細（遮罩摘要、簽發時間、到期時間、剩餘有效時間）
- 支援一鍵強制過期指定 `idno` 的所有有效 Token，或撤銷單筆 Token（透過 `ssoproxy` 管理 API 操作 Redis，所有節點即時生效）


## 啟動方式

1. 先確認 `ssoproxymgr/appsettings.json` 內的資料庫連線與登入帳密已正確設定。
2. 在專案根目錄執行：

```bash
dotnet run --project ssoproxymgr/ssoproxymgr.csproj
```

3. 開啟瀏覽器並進入：

```text
http://localhost:5000/
```

## 登入驗證

進入管理頁面前，會先導向登入頁面。預設帳號密碼定義在 `ssoproxymgr/appsettings.json`：

```json
"ManagerAuth": {
  "Username": "admin",
  "Password": "admin123"
}
```

如果帳號或密碼錯誤，將停留在登入頁面並顯示錯誤訊息。

## 重要檔案

- `ssoproxymgr/Program.cs`：啟動設定、靜態檔案、Cookie 驗證與授權、DI 註冊
- `ssoproxymgr/Views/Shared/_Layout.cshtml`：管理介面共用版面（左側選單、右上角即時公告欄）
- `ssoproxymgr/Controllers/AccountController.cs`：登入與登出
- `ssoproxymgr/Controllers/HomeController.cs`、`Views/Index.cshtml`：系統總覽儀表板
- `ssoproxymgr/Controllers/ProxyController.cs`、`Controllers/ProxyManagerApiController.cs`、`Views/Proxy/Index.cshtml`：Reverse Proxy 設定管理頁面與 API
- `ssoproxymgr/Controllers/BulletinBoardController.cs`、`Controllers/BulletinBoardApiController.cs`、`Views/BulletinBoard/Index.cshtml`：公告欄管理頁面與 API
- `ssoproxymgr/Controllers/StopIndustryController.cs`、`Controllers/StopIndustryApiController.cs`、`Views/StopIndustry/Index.cshtml`：站停業種設定頁面與 API
- `ssoproxymgr/Controllers/TokenController.cs`、`Controllers/TokenApiController.cs`、`Services/TokenManagerService.cs`、`Views/Token/Index.cshtml`：Token 管理頁面、API 與 `ssoproxy` 呼叫服務
- `ssoproxymgr/Controllers/DashboardApiController.cs`：系統總覽統計摘要 API
- `ssoproxymgr/appsettings.json`：資料庫連線與登入設定

## 建議

- 正式環境請變更預設帳密，不要直接使用 `admin/admin123`。
- 若要調整登入 cookie 有效時間，可在 `Program.cs` 內修改 `ExpiresUtc`。
- 發佈功能會先寫入資料庫，再呼叫 `ssoproxy` 的 Publish API，確保資料層與 runtime 層分離。
- `ssoproxy` 的 `/api/Mgr/*` 管理端點已啟用 `BypassIP` 白名單檢核，請確認 `ssoproxy/appsettings.json` 的 `BypassIP` 已包含 `ssoproxymgr` 來源 IP。
