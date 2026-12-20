using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using CesiumLoader.SDK.Logging;
using CesiumLoader.SDK.Networking;
using Core.Net;
using GameLogic;
using party.protocol;
using Tools;
using UnityEngine;

namespace RoomTitle.Modules.CustomRoom
{
    /// <summary>
    /// 「创建房间」上行的房间名壳。
    ///
    /// 游戏创建房间的调用点是 <c>NetManager.inst.RPC.CreateRoomC2S.CreateRoomC2SCall(req)</c> ——
    /// 对 RPCMsgManager 上一个 public 字段的虚调用。把字段换成这个子类，就能在请求发出前改 req.Name，
    /// 再走 base（= 原版逐字节相同的那条路）。纯托管、可还原，不需要原生 Hook。
    /// </summary>
    internal sealed class CreateRoomNameRpc : CreateRoomC2SRPC
    {
        /// <summary>发送前改写请求；异常一律吞掉，绝不挡住原版请求。</summary>
        internal Action<CreateRoomC2S> Prepare;

        public override RPCAsyncResult CreateRoomC2SCall(CreateRoomC2S req)
        {
            if (Prepare != null && req != null)
            {
                try
                {
                    Prepare(req);
                }
                catch
                {
                }
            }

            return base.CreateRoomC2SCall(req);
        }
    }

    /// <summary>
    /// 自定义房名的「网络通道」实验：把房名塞进游戏自己的房间协议，不经过任何中转服务器。
    ///
    /// 依据（反编译 <c>tmp/_decomp_full</c>）：
    /// · <c>party.protocol.CreateRoomC2S</c> 第 2 个字段就是 <c>Name</c>，原版填的是房主昵称
    ///   （<c>UICom_CreateRoom.RequestCreateRoom</c> 传 <c>account.GetName()</c>）；
    /// · <c>party.model.Room</c> 第 2 个字段同样是 <c>Name</c>，服务端在
    ///   <c>CreateRoomS2C.Room</c> / <c>SyncRoomInfo.Room</c> / <c>QueryRoomS2C.Items[].Name</c>
    ///   （<c>RoomShortInfo</c> 第 2 字段）里带回来；
    /// · 原版界面从不读这个字段，所以改了只有读它的 mod 才看得见，普通玩家的画面不变。
    ///
    /// 这里只做两件事：① 开房时把 Name 换成自定义房名；② 定时把服务端下发的房间名打到日志里，
    /// 用来证明「服务端确实把改过的名字存下来并广播出去了」。
    /// </summary>
    internal static class RoomNameRelay
    {
        /// <summary>配置键：是否用游戏协议把房名带出去（默认开）。</summary>
        internal const string ConfigKey = "customRoom.shareName";

        /// <summary>
        /// 自定义房名的隐藏标记（U+2063，不可见）。服务端只把它当普通字符串存，
        /// 原版客户端从不读房间名字段（全树 grep 过），所以这个字符谁也看不见；
        /// 装了模组的客户端靠它区分「自定义房名」和「房主昵称」。
        /// </summary>
        internal const string Marker = "\u2063";

        private const float ProbeIntervalSeconds = 2f;
        private const int ProbeLogBudget = 24;
        private const int MaxListedRooms = 6;

        private static CustomRoomNameController _owner;
        private static IDisposable _subscription;
        private static bool _installFailed;
        private static bool _enabled = true;
        private static float _nextProbeAt;
        private static string _lastSignature;
        private static int _logBudget = ProbeLogBudget;
        private static long _appliedRoomId;
        private static ulong _publishedLobby;
        private static string _publishedName;

        private static string _pendingLog;

        /// <summary>是否启用（配置里可关，关掉就完全按原版发送）。</summary>
        internal static bool Enabled
        {
            get { return _enabled; }
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                Note("房名通道: " + (value ? "已启用，开房时把自定义房名写进 CreateRoomC2S.Name" : "已关闭，完全按原版发送房主昵称"));
            }
        }

        internal static void Tick(CustomRoomNameController owner)
        {
            _owner = owner;

            EnsureInstalled();
            Probe();
            PublishOwnLobby();

            // Steam 大厅那边按自己的节流读；放这里是因为列表一帧一帧地刷新，
            // 房名要在卡片画出来之前就已经在缓存里。
            SteamLobbyNames.Tick();
        }

        /// <summary>
        /// 把自己房间的房名写进自己的 Steam 大厅 —— 这是给「装了本模组的其他玩家」看的通道。
        /// 每个（大厅, 房名）只写一次；大厅号换掉（退了再开）会重新写。
        /// </summary>
        private static void PublishOwnLobby()
        {
            if (!_enabled || !SteamLobbyNames.Enabled) return;

            try
            {
                GameLogicManager gm = SimpleSingletonProvider<GameLogicManager>.inst;
                if (gm == null || gm.room == null) return;

                RoomInfo room = gm.room.curRoomInfo;
                if (room == null || room.Id <= 0) return;

                ulong lobbyId = SteamLobbyNames.LobbyIdOf(room);
                if (lobbyId == 0) return;

                SteamLobbyNames.NoteRoom(room.Id, lobbyId);

                string name = _owner != null && _owner.Store != null ? _owner.Store.LatestName : null;
                name = name ?? string.Empty;

                // 每个（大厅, 房名）只写一次；名字被删掉时也要写一次空值，把旧名字从大厅里抹掉。
                if (_publishedLobby == lobbyId && string.Equals(_publishedName ?? string.Empty, name)) return;
                if (name.Length == 0 && _publishedLobby != lobbyId) return;

                if (SteamLobbyNames.Publish(lobbyId, name))
                {
                    _publishedLobby = lobbyId;
                    _publishedName = name;
                }
            }
            catch
            {
            }
        }

        /// <summary>发送前套上隐藏标记。</summary>
        internal static string Mark(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            return Marker + name;
        }

        /// <summary>剥掉隐藏标记；没有标记就返回 null（= 原版房间，Name 是房主昵称）。</summary>
        internal static string Unmark(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (name[0] != Marker[0]) return null;
            return name.Substring(1);
        }

        internal static string TakePendingLog()
        {
            string text = _pendingLog;
            _pendingLog = null;
            return text;
        }

        /// <summary>给同一模块里的其它通道（Steam 大厅）追加一行日志。</summary>
        [System.Diagnostics.Conditional("DEBUG")]
        internal static void AppendLog(string message)
        {
            Note(message);
        }

        internal static void Dispose()
        {
            try
            {
                if (_subscription != null)
                {
                    _subscription.Dispose();
                    _subscription = null;
                    _installFailed = false;
                    Note("房名通道: 已卸载创建房间的 RPC 拦截，恢复原版字段");
                }
            }
            catch
            {
            }
        }

        [System.Diagnostics.Conditional("DEBUG")]
        private static void Note(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            _pendingLog = _pendingLog == null ? message : _pendingLog + " | " + message;
        }

        private static void EnsureInstalled()
        {
            if (_subscription != null || _installFailed) return;

            try
            {
                _subscription = RpcGate.Install<CreateRoomC2SRPC>(new CreateRoomNameRpc { Prepare = OnCreating }, "RoomTitle");
                if (_subscription == null)
                {
                    _installFailed = true;
                    Note("房名通道: RpcGate 没有装上（没找到 CreateRoomC2S 字段），开房按原版发送");
                }
                else
                {
                    Note("房名通道: 已挂上创建房间的 RPC 拦截（RpcGate.Install<CreateRoomC2SRPC>）");
                }
            }
            catch (Exception e)
            {
                _installFailed = true;
                RoomLog.WarnOnce("房名通道: 挂 RPC 拦截失败", "房名通道: 挂 RPC 拦截失败 " + e.Message);
            }
        }

        /// <summary>真正改写请求的那一步，跑在游戏自己的调用栈里，所以只做最少的事。</summary>
        private static void OnCreating(CreateRoomC2S req)
        {
            if (!_enabled) return;

            string original = req.Name ?? string.Empty;

            string wanted = string.Empty;
            try
            {
                // 房名在这一刻才定下来：读创建页输入框里现在写的字，并就地存进配置。
                // 打字过程中不写配置，用户说的「创建房间的时候保存」就是这个点。
                string typed;
                if (RoomNameSettingBlock.TryGetCreateName(out typed)
                    && _owner != null && _owner.Store != null)
                {
                    wanted = RoomNameStore.Normalize(typed);
                    _owner.Store.SaveLatest(wanted);
                    Note(wanted.Length == 0
                        ? "房名通道: 创建时输入框是空的，按原版发送 Name=「" + original + "」（房主昵称）"
                        : "房名通道: 创建房间时把输入框里的「" + wanted + "」存进配置");
                }
                else if (_owner != null && _owner.Store != null)
                {
                    wanted = _owner.Store.LatestName ?? string.Empty;
                }
            }
            catch
            {
            }

            if (string.IsNullOrEmpty(wanted))
            {
                Note("房名通道: 这次开房没有自定义房名，按原版发送 Name=「" + original + "」（房主昵称）");
                return;
            }

            req.Name = Mark(wanted);
            Note("房名通道: 开房请求的 Name 已改写「" + original + "」→「" + wanted + "」（带隐藏标记，长度 "
                + req.Name.Length.ToString() + "）");
        }

        private static bool _steamProbed;

        /// <summary>
        /// 一次性探一下 Steam 大厅数据接口在不在。房名要跨玩家（甚至不装插件的人）传播，
        /// 唯一不依赖我们自建服务器的载体就是 Steam 大厅元数据；先确认这套 API 没被裁掉。
        /// </summary>
        private static void ProbeSteamOnce()
        {
            if (_steamProbed) return;
            _steamProbed = true;

            try
            {
                Type matchmaking = FindType("Steamworks.SteamMatchmaking");
                if (matchmaking == null)
                {
                    Note("房名通道: 游戏里没有 Steamworks.SteamMatchmaking 类型，Steam 大厅数据这条路走不通");
                    return;
                }

                MethodInfo set = matchmaking.GetMethod("SetLobbyData", new[] { typeof(ulong), typeof(string), typeof(string) });
                MethodInfo get = matchmaking.GetMethod("GetLobbyData", new[] { typeof(ulong), typeof(string) });
                MethodInfo len = matchmaking.GetMethod("GetLobbyDataCount", new[] { typeof(ulong) });
                Note("房名通道: Steamworks 影子=有 SetLobbyData=" + (set != null ? "有" : "无")
                     + " GetLobbyData=" + (get != null ? "有" : "无")
                     + " GetLobbyDataCount=" + (len != null ? "有" : "无"));
            }
            catch (Exception e)
            {
                Note("房名通道: 探测 Steam 大厅接口失败 " + e.GetType().Name + " " + e.Message);
            }
        }

        /// <summary>按全名找类型：先 Type.GetType，再逐个程序集单参 GetType（双参重载会被 IL2CPP 裁掉）。</summary>
        private static Type FindType(string fullName)
        {
            Type found = null;
            try { found = Type.GetType(fullName); } catch { }
            if (found != null) return found;

            Assembly[] asms;
            try { asms = AppDomain.CurrentDomain.GetAssemblies(); } catch { return null; }

            for (int i = 0; i < asms.Length; i++)
            {
                try { found = asms[i].GetType(fullName); } catch { }
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>把服务端发下来的房间名打出来：自己房间的 Name + 列表里前几个房间的 Name。</summary>
        private static void Probe()
        {
            float now = Time.realtimeSinceStartup;
            if (now < _nextProbeAt) return;
            _nextProbeAt = now + ProbeIntervalSeconds;

            ProbeSteamOnce();

            try
            {
                GameLogicManager gm = SimpleSingletonProvider<GameLogicManager>.inst;
                if (gm == null) return;

                StringBuilder sb = new StringBuilder();

                RoomInfo room = null;
                try { room = gm.room != null ? gm.room.curRoomInfo : null; }
                catch { }

                if (room != null)
                {
                    if (room.Id != _appliedRoomId)
                    {
                        _appliedRoomId = room.Id;
                    }

                    string raw = room.Name ?? string.Empty;
                    string custom = Unmark(raw);
                    sb.Append("自己房间 ").Append(room.Id)
                      .Append(" 服务端房名「").Append(custom ?? raw).Append('」')
                      .Append(custom != null ? "(自定义)" : "(房主昵称)");
                }

                List<RoomShortInfo> infos = null;
                try
                {
                    RoomListLogic list = gm.roomList;
                    if (list != null) infos = list.GetRoomLabelInfos();
                }
                catch
                {
                }

                if (infos != null && infos.Count > 0)
                {
                    if (sb.Length > 0) sb.Append(" | ");
                    sb.Append("列表 ").Append(infos.Count).Append(" 个:");
                    int count = Mathf.Min(infos.Count, MaxListedRooms);
                    for (int i = 0; i < count; i++)
                    {
                        RoomShortInfo info = infos[i];
                        if (info == null) continue;
                        string raw = info.Name ?? string.Empty;
                        string custom = Unmark(raw);
                        sb.Append(' ').Append(info.Id).Append("=「").Append(custom ?? raw).Append('」')
                          .Append(custom != null ? "(自定义)" : "")
                          .Append("/大厅=").Append(info.SteamLobbyId);
                    }
                }

                string text = sb.ToString();
                if (text.Length == 0 || text == _lastSignature) return;
                _lastSignature = text;

                if (_logBudget <= 0) return;
                _logBudget--;
                Note("房名通道: " + text);
            }
            catch (Exception e)
            {
                if (_logBudget <= 0) return;
                _logBudget--;
                Note("房名通道: 读房间名失败 " + e.Message);
            }
        }
    }
}
