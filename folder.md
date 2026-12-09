# 羽球比賽即時同步系統 - 專案架構與路徑筆記

## 1. 專案根目錄
* **路徑**：`D:\TFS-Kevin\LiveScoreApp\`

## 2. 專案目錄結構
* **後端 (Backend)**：`D:\TFS-Kevin\LiveScoreApp\backend\`
  * 技術堆疊：C# .NET ASP.NET Core Web API + SignalR Hub (`/scoreHub`)
  * 執行連接埠：`http://localhost:5190`
  * 核心檔案：
    * `Program.cs`（CORS、SignalR、端點設定）
    * `Hubs/ScoreHub.cs`（即時通訊中樞，支援房間群組 `JoinMatch`、`LeaveMatch` 與分數廣播）

* **前端 (Frontend)**：`D:\TFS-Kevin\LiveScoreApp\frontend\`
  * 技術堆疊：Vue 3 + Vue Router + Vite + `@microsoft/signalr`
  * 執行連接埠：`http://localhost:5173`
  * 核心檢視元件 (`src/views/`)：
    * `ManagerView.vue`：大會管理統籌端（多場地即時戰況總覽、賽程點單與指派）
    * `AdminView.vue`：裁判計分控制台（選擇執法場地、加減分、換發球、即時同步）
    * `BoardView.vue`：觀眾大看板端（下拉選擇想觀看的場地、大螢幕比分顯示）
  * 路由與根元件：`src/router/index.js`、`src/App.vue`（含頂部導航列）

## 3. 開發與測試常用指令
* **啟動後端**：
  ```bash
  cd backend
  dotnet run