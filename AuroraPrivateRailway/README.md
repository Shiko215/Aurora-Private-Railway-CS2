# Aurora Private Railway 0.0.3 · CS2 開發測試版

關閉遊戲後，用 Win + R 開啟以下資料夾。若 Mods 不存在，先建立該資料夾。

    %USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods

將壓縮檔內的 AuroraPrivateRailway 資料夾複製進去。確認結果為 Mods\AuroraPrivateRailway\AuroraPrivateRailway.dll。毋須 Node.js、CS2MCP 或 Git。移除時先關閉遊戲，再移走該 Mod 資料夾。

## 實機驗收

1. 啟動遊戲並載入測試城市。留意畫面左上方 Aurora Railway 0.0.3 按鈕。按下後可拖動標題，按 X 收起。
2. LIVE CITY 每三秒讀取 TrainStop、TrainTrack 和 TransportDepot 的 ECS 實體數目。排除已刪除及臨時實體。站點數可能包含多個月台，軌道標記數不代表公里數，車廠涵蓋所有交通類別。
3. TOYOKAWA DEMO 使用虛構地塊及三條預設走線。預算按鈕會重開會議，單位為億日圓。選 390，勾選 Protect shrine，應選北田。再勾 Compensate shops，應改選南岸。按 Approve 後預留 362，餘額 28。
4. 選 350，同時勾選兩項，應暫停提案並禁止批准。取消補償後應恢復南岸提案。按 Reject 不應預留資金。
5. 重新載入城市，確認會議重設且沒有重複面板。若沒有按鈕，查看同一遊戲資料夾的 Logs\AuroraPrivateRailway.log 及 Player.log，搜尋 AuroraPrivateRailway 或 RailwaySystem。

這是英文 Unity IMGUI 測試介面。遊戲資料只用於統計，未接入實際選線。此版不施工、不改市庫、不寫入存檔。建議先以測試城市驗收。已對 Steam build 26983845 的遊戲組件編譯，未驗證實機載入。

DLL SHA-256  377e36a120d6f97755b40e2694c8aeff498a339a30b7197f06a512b10766fa3a

## 原始碼

在 repo 根目錄設定 CS2_PATH 指向含 Cities2.exe 的目錄，執行以下命令。建置不會自動安裝。上面的雜湊值只適用於分發的 Roslyn 編譯版本。

    dotnet build AuroraPrivateRailway -c Release
    dotnet run --project AuroraPrivateRailway.Tests

測試工程只依賴 .NET 8 SDK 和審議模型。