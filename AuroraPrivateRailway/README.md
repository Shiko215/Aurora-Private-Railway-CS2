# Aurora Private Railway 0.1.0 · CS2 開發測試版（整合版）

關閉遊戲後，用 Win + R 開啟以下資料夾。若 Mods 不存在，先建立該資料夾。

    %USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods

將壓縮檔內的 AuroraPrivateRailway 資料夾複製進去。確認結果為 Mods\AuroraPrivateRailway\AuroraPrivateRailway.dll。毋須 Node.js、CS2MCP 或 Git。0.1.0 整合版加入私鐵提案審議：土地交易選好出價公司後按 Review plan，即開審議面板並在地圖顯示該公司走線 ghost（車站、車廠、結構分色）；亦可隨時按 Ctrl+Shift+P 開關面板。批准受雙三分之二同意門檻限制，可有條件批准、退回修訂或拒絕。整合結構與 build/deploy 見 docs/integrated-mod.md。移除時先關閉遊戲，再移走該 Mod 資料夾。

## 土地交易

請在獨立測試存檔使用。普通資金模式的 SELL 會直接增加市庫，無限金錢模式只更新交易帳。遊戲內存檔及市庫入帳尚待實測。不要在停用模組後覆寫需要保留業權的存檔。

1. 打開 Land sales。俯視市內已購地圖格的中央，按 Select 128 m x 128 m plot at crosshair。黃框標示所選網格，地段須落在同一已購圖格內。
2. 檢查報價、計劃及買方現金。選一家公司後按 SELL 確認，或按 Decline 取消。報價以地段座標和公司代號計算，單位是遊戲貨幣。
3. 核對綠框、Owner、Paid、Proceeds 和買方餘額。同地段不可重售。普通模式可暫停模擬核對收入。
4. 另存新檔並重載，按 Review next sold parcel 核對成交。此按鈕切換所選地段，不會移動鏡頭。保存上限 256 筆。若結果不符，請保留原存檔並查看 Logs\\AuroraPrivateRailway.log 的 Sold 和 Restored 紀錄。

業權只在模組內生效。未檢查地面有沒有建築、河道或道路，不會轉移原版圖格、阻止玩家建設或自動開發物業。私鐵計劃是示範用途。Rail trial 是獨立試驗，預算與土地交易分開。

## 鐵路試驗鎖定判斷

檢查 Locked 是否啟用，保留城市解鎖要求。若仍未能選用鐵路，請查看 AuroraPrivateRailway.log 的 Track scan 及 enabled 記錄。

## 原生軌道試建（未實機驗證）

請先另存測試城市。關閉其他建造工具，選 390，勾選 Protect shrine，對準已購買、已解鎖鐵路的城市內空曠平地，按 Preview at camera 及 Approve。留意繞道中段會偏離鏡頭中心。批准只會標黃中段。

1. Check yellow span 會查找原版 Double Train Track 或 Twoway Train Track。沿黃色段兩端的直線取樣 25 次，若水深超過 5 cm、局部坡度超過 4% 或找不到可用軌道便停止。這些限制是試驗設定。原生工具須容許提交，而且臨時網絡須符合單段、無既有物件改動的檢查。檢查本身不提交。換位置需重新檢查。
2. BUILD real track 會重跑檢查並嘗試興建約 120 米獨立直軌。此操作可能花費市庫資金，重設預算或清除預覽不會撤銷施工。每次載入城市最多提交一次。僅測試鐵軌，沒有車站、接駁或列車。尚未驗證其他模組相容性。
3. Track edge found 表示偵測到符合兩端位置的永久軌道。若顯示 Result unconfirmed，請勿假設沒有施工。按 Clear preview，放大檢查。需要還原時，退出並重載原存檔。診斷請看 Logs\\AuroraPrivateRailway.log 的 Trial 記錄。

## 地圖預覽

升級時關閉遊戲，替換同名 DLL，勿同時保留兩份。載入城市，打開 Aurora Railway，選 390，拉遠鏡頭俯視平地，按 Preview at camera。預期見到藍色走線及 S1 至 S4。勾選 Protect shrine，再勾 Compensate shops，比較兩次繞道。移動鏡頭不會移動已定位的走線。再次預覽可重新定位。Approve 轉綠，Reject 或 Clear preview 移除線條。

線形以鏡頭方向為基準，兩端相隔 1.8 公里，中段偏移 0 或正負 240 米。北田及南岸為示範名稱，並非地理方向。線條依 61 個地形取樣點投影，沒有遮擋、碰撞、坡度、河流或業權檢查，不能據此判斷能否施工。

## 實機驗收

1. 啟動遊戲並載入測試城市。留意畫面左上方 Aurora Railway 0.1.0 按鈕。按下後可拖動標題，按 X 收起。
2. LIVE CITY 每三秒讀取 TrainStop、TrainTrack 和 TransportDepot 的 ECS 實體數目。排除已刪除及臨時實體。站點數可能包含多個月台，軌道標記數不代表公里數，車廠涵蓋所有交通類別。
3. TOYOKAWA DEMO 使用虛構地塊及三條預設走線。預算按鈕會重開會議，單位為億日圓。選 390，勾選 Protect shrine，應選北田。再勾 Compensate shops，應改選南岸。按 Approve 後預留 362，餘額 28。
4. 選 350，同時勾選兩項，應暫停提案並禁止批准。取消補償後應恢復南岸提案。按 Reject 不應預留資金。
5. 重新載入城市，確認會議重設且沒有重複面板。若沒有按鈕，查看同一遊戲資料夾的 Logs\AuroraPrivateRailway.log 及 Player.log，搜尋 AuroraPrivateRailway 或 RailwaySystem。

這是英文 Unity IMGUI 測試介面。遊戲資料只用於統計及地形投影，未接入實際選線。BUILD 會嘗試改動城市，可能扣除市庫資金。請用測試存檔。已對 Steam build 26983845 的遊戲組件編譯，未驗證實機載入。

DLL SHA-256  F7B2A5EEE56B778851F84BF5C0F1CE437D245907A4538030DB02C14D546E2EE9

## 原始碼

在 repo 根目錄設定 CS2_PATH 指向含 Cities2.exe 的目錄，執行以下命令。建置不會自動安裝。上面的雜湊值只適用於分發的 Roslyn 編譯版本。

    dotnet build AuroraPrivateRailway -c Release
    dotnet run --project AuroraPrivateRailway.Tests

測試工程只依賴 .NET 8 SDK 和審議模型。