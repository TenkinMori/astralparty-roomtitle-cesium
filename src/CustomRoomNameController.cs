using System;
using CesiumLoader.SDK.Configuration;
using GameLogic;
using Tools;
using CesiumLoader.SDK.Logging;
using UnityEngine;

namespace RoomTitle.Modules.CustomRoom
{
    /// <summary>
    /// 自定义房名（UI 层）。
    ///
    /// 这一轮只做本机：房名存进 config.json，房间设置里点「确定」保存，
    /// 房间列表上自己那个房间的卡片会清掉标签、写上房名。之后接服务器时只换
    /// <see cref="RoomNameStore"/> 这一层（上传/拉取），两个界面不用动。
    /// </summary>
    internal sealed class CustomRoomNameController
    {
        private const double UiIntervalSeconds = 0.1;

        private readonly ModConfig _config;
        private readonly ModLogger _log;
        private readonly RoomNameStore _store;

        private ConfigHotReload _hot;
        private double _nextUiAt;
        private int _uiErrorCount;

        internal CustomRoomNameController(ModConfig config, ModLogger log)
        {
            _config = config;
            _log = log;
            _store = new RoomNameStore(config);
        }

        internal RoomNameStore Store { get { return _store; } }

        internal void OnLoad()
        {
            RoomLog.Reset(_log);
            _hot = new ConfigHotReload(_config);

            ReadShareConfig();

            if (_log != null)
            {
                string latest = string.IsNullOrEmpty(_store.LatestName) ? "" : "，最近一个「" + _store.LatestName + "」";
                RoomLog.Info(_log, "自定义房名: 已加载，本机记录 " + _store.Count + " 个房名" + latest);
            }
        }

        internal void OnConfigChanged()
        {
            _store.Reload();

            if (_config == null) return;
            RoomNameRelay.Enabled = _config.GetBool(RoomNameRelay.ConfigKey, true);
            SteamLobbyNames.Enabled = _config.GetBool(SteamLobbyNames.ConfigKey, true);
            RelayRooms.Enabled = _config.GetBool(RelayRooms.EnabledKey, true);
            RelayRooms.Url = _config.GetString(RelayRooms.UrlKey, RelayRooms.DefaultUrl);
        }

        /// <summary>房间设置里点了「确定」。</summary>
        internal void OnNameSaved(long roomId, string name)
        {
            // 改完立刻推给中转服务器，不等下一轮轮询；别人刷新列表就能看到新名字。
            RelayRooms.Publish(roomId, name);
            RelayRooms.FlushNow();

            if (_log == null) return;

            if (string.IsNullOrEmpty(name))
            {
                RoomLog.Info(_log, "自定义房名: 房间 " + roomId + " 已清空，恢复默认房间名");
            }
            else
            {
                RoomLog.Info(_log, "自定义房名: 房间 " + roomId + " 的房名保存为「" + name + "」");
            }
        }

        internal void OnUpdate()
        {
            if (_hot != null) _hot.Poll(OnConfigChanged);

            double now = Time.realtimeSinceStartup;
            if (now < _nextUiAt) return;
            _nextUiAt = now + UiIntervalSeconds;

            // 网络通道单独兜异常，UI 那边出问题不影响拦截器挂着
            try
            {
                PublishOwn();
                RoomNameRelay.Tick(this);
                RelayRooms.Tick();
                Flush(RoomNameRelay.TakePendingLog());
                Flush(RelayRooms.TakePendingLog());
            }
            catch (Exception e)
            {
                if (_uiErrorCount++ < 3 && _log != null) _log.Warn("自定义房名 网络通道失败: " + e.Message);
            }

            try
            {
                RoomNameSettingBlock.Tick(this);
                RoomNameListDecorator.Tick(this);

                Flush(RoomNameSettingBlock.TakePendingLog());
                Flush(RoomNameListDecorator.TakePendingLog());
            }
            catch (Exception e)
            {
                if (_uiErrorCount++ < 3 && _log != null) _log.Warn("自定义房名 UI 挂载失败: " + e.Message);
            }
        }

        /// <summary>
        /// 房名「带出去」的开关。默认开：开房时把自定义房名写进游戏自己的 CreateRoomC2S.Name，
        /// 不经过任何中转服务器；关掉就完全按原版发送房主昵称。
        /// </summary>
        private void ReadShareConfig()
        {
            if (_config == null) return;

            bool changed = _config.SetDefault(RoomNameRelay.ConfigKey, true, ConfigDoc.Of(
                "开房时把自定义房名写进游戏自己的创建房间请求（CreateRoomC2S.Name）。开了以后，服务端会把房间名存下来并广播给客户端，装了本模组的人能在房间里和房间列表里看到；游戏原版界面不显示这个字段，普通玩家画面不变。不需要任何中转服务器。",
                "開房時把自訂房名寫進遊戲自己的建立房間請求（CreateRoomC2S.Name）。開了之後，伺服器會把房間名存下來並廣播給客戶端，裝了本模組的人能在房間裡和房間列表裡看到；遊戲原版介面不顯示這個欄位，一般玩家畫面不變。不需要任何中轉伺服器。",
                "Put the custom room name into the game's own create-room request (CreateRoomC2S.Name). The server stores it and broadcasts it to clients, so anyone running this mod sees it in the room and the room list. The vanilla UI never shows this field, so other players' screens are unchanged. No relay server needed.",
                "ルーム作成時にカスタムルーム名をゲーム自身の CreateRoomC2S.Name に書き込みます。サーバーが保存してクライアントへ配信するため、本 MOD を入れている人はルーム画面とルーム一覧で確認できます。バニラ UI はこのフィールドを表示しないため、通常プレイヤーの画面は変わりません。中継サーバーは不要です。"));

            if (changed) _config.SaveIfDirty();

            RoomNameRelay.Enabled = _config.GetBool(RoomNameRelay.ConfigKey, true);

            bool steamChanged = _config.SetDefault(SteamLobbyNames.ConfigKey, true, ConfigDoc.Of(
                "把自己房间的自定义房名写进这间房的 Steam 大厅数据（键 " + SteamLobbyNames.DataKey + "）。这是不需要中转服务器的跨玩家通道：任何装了本模组的人打开房间列表时，会从大厅里把房名读回来显示。不装模组的玩家画面完全不变——原版客户端从不读大厅里的这个键。关掉就只在自己本机显示。",
                "把自己房間的自訂房名寫進這間房的 Steam 大廳資料（鍵 " + SteamLobbyNames.DataKey + "）。這是不需要中轉伺服器的跨玩家通道：任何裝了本模組的人打開房間列表時，會從大廳裡把房名讀回來顯示。沒裝模組的玩家畫面完全不變——原版客戶端從不讀大廳裡的這個鍵。關掉就只在自己本機顯示。",
                "Write your room's custom name into that room's Steam lobby data (key " + SteamLobbyNames.DataKey + "). This is the cross-player channel that needs no relay server: anyone running this mod reads the name back from the lobby when they open the room list. Players without the mod see nothing new — the vanilla client never reads this key. Turn it off to keep the name local only.",
                "自分の部屋のカスタム名を、その部屋の Steam ロビーデータ（キー " + SteamLobbyNames.DataKey + "）に書き込みます。中継サーバー不要のクロスプレイヤー経路で、本 MOD を入れている人がルーム一覧を開くとロビーから名前を読み戻して表示します。MOD を入れていない人の画面は変わりません（バニラのクライアントはこのキーを読まないため）。オフにすると自分のローカル表示だけになります。"));

            if (steamChanged) _config.SaveIfDirty();

            SteamLobbyNames.Enabled = _config.GetBool(SteamLobbyNames.ConfigKey, true);

            bool urlChanged = _config.SetDefault(RelayRooms.UrlKey, RelayRooms.DefaultUrl, ConfigDoc.Of(
                "自定义房名的中转服务器地址。游戏服务端不会把 CreateRoomC2S.Name 放进房间列表，Steam 大厅又只有装了模组的人看得见，所以走自建的中转服务：房主上传「房间号 → 房名」，别人开列表时来问一次。服务端在本工程的 server/OptiRelay（dotnet run 或 OptiRelay.exe，默认端口 8790），要在外网用就填自己的地址。",
                "自訂房名的中轉伺服器位址。遊戲伺服器不會把 CreateRoomC2S.Name 放進房間列表，Steam 大廳又只有裝了模組的人看得見，所以走自建的中轉服務：房主上傳「房間號 → 房名」，別人開列表時來問一次。伺服器在本專案的 server/OptiRelay（dotnet run 或 OptiRelay.exe，預設埠 8790），要在外網用就填自己的位址。",
                "Relay server address for custom room names. The game server never puts CreateRoomC2S.Name into the room list, and Steam lobby data is only visible to players who run this mod, so we use a small relay server: hosts upload room id to name, clients ask for the names in the list they are showing. The server lives in server/OptiRelay of this project (dotnet run or OptiRelay.exe, default port 8790); put your own address here to use it over the internet.",
                "カスタムルーム名の中継サーバーのアドレス。ゲームサーバーは CreateRoomC2S.Name をルーム一覧に入れず、Steam ロビーも MOD 導入者しか見えないため、自前の中継サーバーを使います。ホストが「ルームID → ルーム名」をアップロードし、他の人は一覧を開いたときに問い合わせます。サーバーは本プロジェクトの server/OptiRelay（dotnet run または OptiRelay.exe、既定ポート 8790）。外部から使う場合は自分のアドレスを入れてください。"));

            if (urlChanged) _config.SaveIfDirty();

            string configuredUrl = _config.GetString(RelayRooms.UrlKey, RelayRooms.DefaultUrl);
            RelayRooms.Url = configuredUrl;

            bool relayChanged = _config.SetDefault(RelayRooms.EnabledKey, true, ConfigDoc.Of(
                "通过中转服务器同步自定义房名：把自己房间的房名上传，把列表里别人房间的房名拉回来。关掉就只在本机显示。",
                "透過中轉伺服器同步自訂房名：把自己房間的房名上傳，把列表裡別人房間的房名拉回來。關掉就只在本機顯示。",
                "Sync custom room names through the relay server: upload your own room's name and fetch other rooms' names for the list. Turn it off to keep everything local.",
                "中継サーバー経由でカスタムルーム名を同期します。自分の部屋の名前をアップロードし、一覧に表示する他の部屋の名前を取得します。オフにするとローカルのみになります。"));

            if (relayChanged) _config.SaveIfDirty();

            RelayRooms.Enabled = _config.GetBool(RelayRooms.EnabledKey, true);

            if (_log != null)
            {
                RoomLog.Info(_log, "自定义房名: 中转服务器 " + RelayRooms.Url + (RelayRooms.Enabled ? "（已启用）" : "（已关闭）"));
            }
        }

        /// <summary>自己房间的房名每轮都同步一次：服务器重启或清空之后能自己长回来。</summary>
        private void PublishOwn()
        {
            if (!RelayRooms.Enabled) return;

            try
            {
                GameLogicManager gm = SimpleSingletonProvider<GameLogicManager>.inst;
                RoomLogic room = gm != null ? gm.room : null;
                RoomInfo info = room != null ? room.curRoomInfo : null;
                if (info == null || info.Id <= 0) return;

                RelayRooms.Publish(info.Id, _store.Get(info.Id));
            }
            catch
            {
            }
        }

        [System.Diagnostics.Conditional("DEBUG")]
        private void Flush(string note)
        {
            if (string.IsNullOrEmpty(note) || _log == null) return;
            RoomLog.Info(_log, note);
        }

        internal void OnUnload()
        {
            RoomLog.Reset(null);
            RoomNameRelay.Dispose();
            RoomNameSettingBlock.Detach();
            RoomNameListDecorator.Detach();
        }
    }
}
