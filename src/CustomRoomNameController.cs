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
            RelayRooms.Protocol = _config.GetString(RelayRooms.ProtocolKey, RelayRooms.DefaultProtocol);
            RelayRooms.RegionOverride = _config.GetString(RelayRooms.RegionKey, RelayRooms.DefaultRegion);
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
                "将已审核房名附加到建房请求。",
                "將已審核房名附加到建房請求。",
                "Include approved names in room creation requests.",
                "承認済みの名前をルーム作成リクエストに含めます。"));

            if (changed) _config.SaveIfDirty();

            RoomNameRelay.Enabled = _config.GetBool(RoomNameRelay.ConfigKey, true);

            bool steamChanged = _config.SetDefault(SteamLobbyNames.ConfigKey, true, ConfigDoc.Of(
                "将已审核房名同步到 Steam 大厅。",
                "將已審核房名同步到 Steam 大廳。",
                "Share approved names via Steam.",
                "承認済みの名前を Steam で共有します。"));

            if (steamChanged) _config.SaveIfDirty();

            SteamLobbyNames.Enabled = _config.GetBool(SteamLobbyNames.ConfigKey, true);

            bool urlChanged = _config.SetDefault(RelayRooms.UrlKey, RelayRooms.DefaultUrl, ConfigDoc.Of(
                "中转服务基础地址（包含 http:// 或 https://，不加 /api）。默认使用社区公益中转 https://rt.hiynet.com；留空不连接。",
                "中轉服務基礎網址（包含 http:// 或 https://，不加 /api）。預設使用社群公益中轉 https://rt.hiynet.com；留空不連線。",
                "Relay base URL (with http:// or https://, without /api). Defaults to community relay https://rt.hiynet.com; leave blank to disable.",
                "中継サーバーのベース URL（http:// または https://、末尾の /api 不要）。既定値はコミュニティ中継 https://rt.hiynet.com、空欄で無効。"));

            if (urlChanged) _config.SaveIfDirty();

            string configuredUrl = _config.GetString(RelayRooms.UrlKey, RelayRooms.DefaultUrl);
            RelayRooms.Url = configuredUrl;

            bool protoChanged = _config.SetDefault(RelayRooms.ProtocolKey, RelayRooms.DefaultProtocol, ConfigDoc.Of(
                "中转协议模式：auto（默认，优先 JSON v1，不支持时自动降级为 OptiRelay 纯文本）、v1、legacy。",
                "中轉協議模式：auto（預設，優先 JSON v1，不支援時自動降級為 OptiRelay 純文字）、v1、legacy。",
                "Relay protocol mode: auto (default, prefers JSON v1 and falls back to OptiRelay plain text), v1, or legacy.",
                "中継プロトコル: auto（既定、JSON v1 を優先し非対応時は OptiRelay 互換テキストへ自動フォールバック）、v1、legacy。"));

            if (protoChanged) _config.SaveIfDirty();
            RelayRooms.Protocol = _config.GetString(RelayRooms.ProtocolKey, RelayRooms.DefaultProtocol);

            bool regionChanged = _config.SetDefault(RelayRooms.RegionKey, RelayRooms.DefaultRegion, ConfigDoc.Of(
                "房名中转区服：auto（默认，按客户端自动识别 cn / int），或手动指定 cn / int / jp / kr / us。",
                "房名中轉區服：auto（預設，依客戶端自動識別 cn / int），或手動指定 cn / int / jp / kr / us。",
                "Relay region: auto (default, auto-detects cn/int from game client), or explicit cn / int / jp / kr / us.",
                "中継リージョン: auto（既定、クライアントから cn/int を自動判定）、または cn / int / jp / kr / us を指定。"));

            if (regionChanged) _config.SaveIfDirty();
            RelayRooms.RegionOverride = _config.GetString(RelayRooms.RegionKey, RelayRooms.DefaultRegion);

            bool relayChanged = _config.SetDefault(RelayRooms.EnabledKey, true, ConfigDoc.Of(
                "启用房名中转。需填写 customRoom.relayUrl，独立于 Steam 同步。",
                "啟用房名中轉。需填寫 customRoom.relayUrl，獨立於 Steam 同步。",
                "Enable the configured relay independently of Steam sharing.",
                "Steam 同期とは別に、設定した中継サービスを有効にします。"));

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

                var activeName = _store.Get(info.Id);
                if (activeName.Length > 0) RelayRooms.Publish(info.Id, activeName);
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
