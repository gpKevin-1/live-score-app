# LiveScoreApp 專案架構

## 專案位置

`D:\TFS-Kevin\LiveScoreApp\`

## 實際執行架構

- 前端固定使用：`frontend/`
- 後端固定使用：`backend/`
- 根目錄不包含目前執行中的前端程式；前端程式與設定均位於 `frontend/`。

## 目前實際目錄結構

以下結構依目前專案檔案整理；`.git`、`.vs`、`node_modules`、`bin`、`obj`、`dist` 與 `coverage` 等工具或產生資料夾未列出。根目錄目前未列入前端執行所需的 `package.json`、`src/` 或 `vite.config.js`，實際前端設定全部位於 `frontend/`。

```text
LiveScoreApp/
├─ backend/                              # 實際執行的 ASP.NET Core 後端
│  ├─ Controllers/
│  │  ├─ MatchesController.cs            # 比賽 API
│  │  ├─ MatchHistoryController.cs       # 比賽歷史 API
│  │  ├─ RegistrationsController.cs      # 報名 API
│  │  └─ ScheduleTimetablesController.cs # 賽程表 API
│  ├─ Hubs/
│  │  └─ ScoreHubs.cs                    # SignalR 即時比分同步
│  ├─ Properties/
│  │  └─ launchSettings.json             # 後端啟動設定
│  ├─ appsettings.json                   # 一般環境設定
│  ├─ appsettings.Development.json       # 開發環境設定
│  ├─ Dockerfile                         # 後端容器設定
│  ├─ LiveScoreBackend.csproj             # .NET 專案檔
│  ├─ LiveScoreBackend.csproj.user        # 使用者專案設定
│  ├─ LiveScoreBackend.http               # API 測試請求
│  └─ Program.cs                          # 後端啟動與服務設定
│
├─ frontend/                             # 實際執行的 Vue/Vite 前端
│  ├─ public/
│  │  └─ favicon.ico
│  ├─ src/
│  │  ├─ components/
│  │  │  └─ ScheduleTimetableModal.vue   # 賽程表彈出視窗
│  │  ├─ router/
│  │  │  └─ index.js                     # 前端路由
│  │  ├─ stores/
│  │  │  └─ counter.js                   # 狀態管理
│  │  ├─ views/
│  │  │  ├─ AdminView.vue                 # 裁判計分畫面
│  │  │  ├─ BoardView.vue                 # 觀眾比分看板
│  │  │  ├─ ManagerView.vue               # 管理者畫面
│  │  │  ├─ MatchDrawView.vue             # 賽程抽籤畫面
│  │  │  ├─ RegistrationHomeView.vue      # 報名首頁
│  │  │  └─ SingleRegistrationView.vue   # 單筆報名畫面
│  │  ├─ App.vue                          # Vue 根元件
│  │  ├─ MainPlace.vue                    # 主要頁面元件
│  │  └─ main.js                          # 前端進入點
│  ├─ .gitignore
│  ├─ .vscode/                            # frontend 專用 VS Code 設定
│  ├─ folder.md                           # frontend 專案說明
│  ├─ index.html
│  ├─ jsconfig.json
│  ├─ package.json                        # frontend 相依套件
│  ├─ package-lock.json
│  ├─ README.md
│  ├─ vercel.json                         # Vercel 部署設定
│  └─ vite.config.js                      # Vite 設定
│
├─ .github/
│  └─ copilot-instructions.md             # 專案 AI 程式修改規範
├─ .vscode/                               # 根目錄 VS Code 設定
├─ .gitignore
├─ explane.txt                            # 專案文字說明
├─ folder.md                              # 本檔案：專案架構說明
└─ README.md                              # 專案說明
```

## 後端架構

- 技術：C#、ASP.NET Core Web API、SignalR。
- API Controller 位於 `backend/Controllers/`。
- 即時比分通訊位於 `backend/Hubs/ScoreHubs.cs`。
- 後端專案檔為 `backend/LiveScoreBackend.csproj`。

啟動後端：

```bash
cd backend
dotnet run
```

## 前端架構

實際執行的前端位於 `frontend/`，使用 Vue 3、Vue Router 與 Vite，包含報名、賽程及比分功能：

- `frontend/src/components/ScheduleTimetableModal.vue`：賽程表彈出視窗。
- `frontend/src/views/MatchDrawView.vue`：賽程抽籤畫面。
- `frontend/src/views/RegistrationHomeView.vue`：報名首頁。
- `frontend/src/views/SingleRegistrationView.vue`：單筆報名畫面。
- `frontend/src/views/AdminView.vue`：裁判計分與比分控制。
- `frontend/src/views/BoardView.vue`：觀眾即時比分看板。
- `frontend/src/views/ManagerView.vue`：管理者查看與管理比賽。

啟動前端：

```bash
cd frontend
npm install
npm run dev
```

## 注意事項

- 修改前端功能時，請固定修改 `frontend/`。
- 修改後端功能時，請固定修改 `backend/`。
- `.github/copilot-instructions.md` 為專案修改規範，內容要求主要執行版本使用 `frontend/` 與 `backend/`。
- 根目錄目前主要放置專案文件、工具設定與說明檔，不是前端執行入口；目前掃描到的主要根目錄檔案為 `.gitignore`、`explane.txt`、`folder.md` 與 `README.md`。