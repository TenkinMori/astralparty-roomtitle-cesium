using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using CesiumLoader.SDK.Logging;
using UnityEngine;

namespace RoomTitle.Modules.CustomRoom
{
    /// <summary>
    /// 房名的 Steam 大厅通道（不经过任何中转服务器）。
    ///
    /// 服务端生成的房间列表不带 Name（13.6.25.2 实测），但列表里每个房间都带
    /// <c>RoomShortInfo.SteamLobbyId</c> —— 房主开房时游戏自己
    /// <c>SteamMatchmaking.CreateLobbyAsync(4)</c> 建了 Steam 大厅。大厅支持键值数据：
    /// 房主（装了本模组的那位）把房名写进大厅的 <see cref="DataKey"/>，其他装了本模组的人
    /// 从房间列表拿到大厅号后读回来 —— 全程走 Steam 自己的基础设施，零服务器成本。
    ///
    /// 局限（必须说清楚）：读大厅数据也要有代码去读，所以**只有装了本模组的人能看到**；
    /// 不装插件的人画面完全不变。这也是这一轮用户选定的路线。
    ///
    /// 全部走反射：游戏的 Steamworks 是 IL2CPP 镜像里的一部分，本工程没有它的托管程序集，
    /// 编译期不能引用；而且 IL2CPP 只保留游戏自己用到的成员，所以 <c>SetData/GetData</c>
    /// 是否还在必须运行时探测（<see cref="Resolve"/> 会把结论写日志）。
    /// </summary>
    internal static class SteamLobbyNames
    {
        /// <summary>大厅里存房名的键。带模组前缀，避免和别人的键撞。</summary>
        internal const string DataKey = "OptiEngine.RoomName";

        /// <summary>配置键：关掉就完全不碰 Steam 大厅。</summary>
        internal const string ConfigKey = "customRoom.shareSteam";

        private const float ReadIntervalSeconds = 2f;
        private const float RetrySeconds = 6f;

        /// <summary>房间号 → 大厅号（由列表快照注册，读名字时用来定位）。</summary>
        private static readonly Dictionary<long, ulong> RoomLobby = new Dictionary<long, ulong>();

        /// <summary>大厅号 → 读到的房名。空串表示「问过了，没有」。</summary>
        private static readonly Dictionary<ulong, string> Cache = new Dictionary<ulong, string>();

        /// <summary>大厅号 → 下次值得再读的时间（Steam 的数据是异步到本地缓存的，要重试）。</summary>
        private static readonly Dictionary<ulong, float> RetryAt = new Dictionary<ulong, float>();

        private static readonly List<ulong> Pending = new List<ulong>();

        private static bool _resolved;
        private static bool _resolveFailed;

        private static Type _lobbyType;
        private static Type _steamIdType;
        private static Type _matchmakingType;
        private static FieldInfo _lobbyIdField;
        private static PropertyInfo _lobbyIdProperty;
        private static MethodInfo _getDataStatic;
        private static MethodInfo _setDataStatic;
        private static ConstructorInfo _steamIdCtor;
        private static MethodInfo _steamIdFromUlong;
        private static MethodInfo _getData;
        private static MethodInfo _setData;
        private static MethodInfo _refresh;
        private static MethodInfo _requestLobbyData;

        private static float _nextReadAt;
        private static int _logBudget = 40;
        private static bool _readBroken;

        internal static bool Enabled = true;

        internal static int CacheCount { get { return Cache.Count; } }

        /// <summary>列表快照里登记「这个房间对应哪个大厅」。</summary>
        internal static void NoteRoom(long roomId, ulong lobbyId)
        {
            if (roomId <= 0 || lobbyId == 0) return;
            RoomLobby[roomId] = lobbyId;
        }

        internal static ulong LobbyOf(long roomId)
        {
            ulong lobbyId;
            return RoomLobby.TryGetValue(roomId, out lobbyId) ? lobbyId : 0UL;
        }

        /// <summary>
        /// 从 <c>GameLogic.RoomInfo</c> 取自己房间的大厅号。
        /// 它的属性类型是 Facepunch 的 <c>SteamId</c>（本工程没有那个程序集，不能写类型名），
        /// 所以走反射取 <c>steamLobbyId</c> 再取它的 <c>Value</c>。
        /// </summary>
        internal static ulong LobbyIdOf(object roomInfo)
        {
            if (roomInfo == null) return 0UL;

            try
            {
                PropertyInfo lobby = roomInfo.GetType().GetProperty("steamLobbyId");
                if (lobby == null) return 0UL;

                object steamId = lobby.GetValue(roomInfo, null);
                if (steamId == null) return 0UL;

                Type idType = steamId.GetType();
                PropertyInfo value = idType.GetProperty("Value");
                if (value != null) return Convert.ToUInt64(value.GetValue(steamId, null));

                FieldInfo field = idType.GetField("Value");
                if (field != null) return Convert.ToUInt64(field.GetValue(steamId));
            }
            catch
            {
            }

            return 0UL;
        }

        /// <summary>缓存里这个大厅的房名（没有返回 null）。</summary>
        internal static string Peek(ulong lobbyId)
        {
            if (!Enabled || lobbyId == 0) return null;

            string name;
            if (Cache.TryGetValue(lobbyId, out name)) return name;

            if (Pending.Count < 24 && !Pending.Contains(lobbyId)) Pending.Add(lobbyId);
            return null;
        }

        /// <summary>房主把自定义房名写进自己的大厅。返回是否成功。</summary>
        internal static bool Publish(ulong lobbyId, string name)
        {
            if (!Enabled || lobbyId == 0) return false;

            // 空名字 = 把大厅里那条清掉（用户把房名删了，别人就不该再看到旧名字）。
            string value = name ?? string.Empty;
            if (!Resolve()) return false;
            if (_setData == null && _setDataStatic == null)
            {
                Note("Steam 大厅: 没有 SetData，房名没法写进大厅（本模组只读不写）");
                return false;
            }

            try
            {
                object result;
                if (_setData != null)
                {
                    object lobby = MakeLobby(lobbyId);
                    if (lobby == null) { Note("Steam 大厅: 造不出 Lobby 对象，发布跳过"); return false; }
                    result = _setData.Invoke(lobby, new object[] { DataKey, value });
                }
                else
                {
                    object steamId = MakeSteamId(lobbyId);
                    if (steamId == null) { Note("Steam 大厅: 造不出 SteamId，发布跳过"); return false; }
                    result = _setDataStatic.Invoke(null, new[] { steamId, (object)DataKey, value });
                }
                bool ok = !(result is bool) || (bool)result;

                if (ok) Cache[lobbyId] = value;

                Note("Steam 大厅: 房名「" + (value.Length == 0 ? "(空)" : value) + "」"
                     + (ok ? "已写进大厅 " : "写入被拒，大厅 ") + lobbyId);
                return ok;
            }
            catch (Exception e)
            {
                RoomLog.WarnOnce("Steam 大厅: 写房名失败", "Steam 大厅: 写房名失败 " + Describe(e));
                return false;
            }
        }

        /// <summary>每帧调：按节流把排队的大厅读一遍，读到的写缓存。</summary>
        internal static void Tick()
        {
            if (!Enabled) return;

            float now = Time.realtimeSinceStartup;
            if (now < _nextReadAt) return;
            _nextReadAt = now + ReadIntervalSeconds;

            if (Pending.Count == 0) return;

            if (!Resolve()) return;
            if (_readBroken)
            {
                // 读大厅一直空引用（当前游戏版本拿不到可用的大厅数据）：别每 2 秒刷几十条日志。
                Pending.Clear();
                return;
            }
            if (_getData == null)
            {
                Note("Steam 大厅: 没有 GetData，读不了别人的房名");
                Pending.Clear();
                return;
            }

            ulong[] batch = Pending.ToArray();
            for (int i = 0; i < batch.Length; i++)
            {
                ulong lobbyId = batch[i];
                float due;
                if (RetryAt.TryGetValue(lobbyId, out due) && now < due) continue;

                string name = ReadOnce(lobbyId);
                if (!string.IsNullOrEmpty(name))
                {
                    Cache[lobbyId] = name;
                    RetryAt.Remove(lobbyId);
                    Pending.Remove(lobbyId);
                    Note("Steam 大厅: 大厅 " + lobbyId + " 的房名「" + name + "」");
                    continue;
                }

                // Steam 的大厅数据是异步拉进本地缓存的：再请求一次，过几秒重读；
                // 试满两轮就认定这间大厅没有房名（房主没装模组 / 没写）。
                float firstAsked;
                if (!RetryAt.TryGetValue(lobbyId, out firstAsked))
                {
                    RetryAt[lobbyId] = now + RetrySeconds;
                    RequestData(lobbyId);
                }
                else if (now - (firstAsked - RetrySeconds) >= RetrySeconds * 2f)
                {
                    Cache[lobbyId] = string.Empty;
                    RetryAt.Remove(lobbyId);
                    Pending.Remove(lobbyId);
                }
                else
                {
                    RequestData(lobbyId);
                }
            }
        }

        private static string ReadOnce(ulong lobbyId)
        {
            try
            {
                object value;
                if (_getData != null)
                {
                    object lobby = MakeLobby(lobbyId);
                    if (lobby == null) return null;
                    value = _getData.Invoke(lobby, new object[] { DataKey });
                }
                else if (_getDataStatic != null)
                {
                    object steamId = MakeSteamId(lobbyId);
                    if (steamId == null) return null;
                    value = _getDataStatic.Invoke(null, new[] { steamId, (object)DataKey });
                }
                else
                {
                    return null;
                }

                string text = value as string;
                if (string.IsNullOrEmpty(text)) return null;

                text = RoomNameStore.Normalize(text);
                return string.IsNullOrEmpty(text) ? null : text;
            }
            catch (Exception e)
            {
                if (!_readBroken)
                {
                    _readBroken = true;
                    Note("Steam 大厅: 读大厅报错（" + Describe(e) + "），这条通道这次会话里先不读了");
                }
                return null;
            }
        }

        /// <summary>让 Steam 去拉这间大厅的数据（有 RequestLobbyData 就调，没有就 Refresh）。</summary>
        private static void RequestData(ulong lobbyId)
        {
            try
            {
                if (_requestLobbyData != null)
                {
                    _requestLobbyData.Invoke(null, new[] { MakeSteamId(lobbyId) });
                    return;
                }

                if (_refresh != null)
                {
                    object lobby = MakeLobby(lobbyId);
                    if (lobby != null) _refresh.Invoke(lobby, null);
                }
            }
            catch
            {
            }
        }

        private static object MakeSteamId(ulong lobbyId)
        {
            try
            {
                if (_steamIdCtor != null) return _steamIdCtor.Invoke(new object[] { lobbyId });
                if (_steamIdFromUlong != null) return _steamIdFromUlong.Invoke(null, new object[] { lobbyId });

                // 最后一招：SteamId 能无参构造就造一个，再把 Value 填进去。
                if (_steamIdType != null)
                {
                    object id = Activator.CreateInstance(_steamIdType);
                    FieldInfo field = _steamIdType.GetField("Value");
                    if (field != null) { field.SetValue(id, lobbyId); return id; }

                    PropertyInfo property = _steamIdType.GetProperty("Value");
                    if (property != null && property.CanWrite) { property.SetValue(id, lobbyId, null); return id; }
                }
            }
            catch
            {
            }
            return null;
        }

        private static object MakeLobby(ulong lobbyId)
        {
            try
            {
                object steamId = MakeSteamId(lobbyId);
                if (steamId == null || _lobbyType == null) return null;

                object lobby = Activator.CreateInstance(_lobbyType);
                if (_lobbyIdField != null)
                {
                    _lobbyIdField.SetValue(lobby, steamId);
                }
                else if (_lobbyIdProperty != null && _lobbyIdProperty.CanWrite)
                {
                    _lobbyIdProperty.SetValue(lobby, steamId, null);
                }
                else
                {
                    return null;
                }

                return lobby;
            }
            catch
            {
            }
            return null;
        }

        /// <summary>一次性解析 Steamworks 类型和成员，结论写日志（只写一次）。</summary>
        private static bool Resolve()
        {
            if (_resolved) return !_resolveFailed;
            _resolved = true;

            try
            {
                _lobbyType = FindType("Steamworks.Data.Lobby");
                _matchmakingType = FindType("Steamworks.SteamMatchmaking");

                if (_lobbyType == null)
                {
                    _resolveFailed = true;
                    Note("Steam 大厅: 游戏里找不到 Steamworks.Data.Lobby，这条通道不可用");
                    return false;
                }

                // Facepunch 的 Lobby.Id 可能是 internal 字段或只读属性，三种形态都试一遍。
                const BindingFlags anyInstance =
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                _lobbyIdField = _lobbyType.GetField("Id", anyInstance);
                if (_lobbyIdField == null) _lobbyIdProperty = _lobbyType.GetProperty("Id", anyInstance);

                _getData = FindInstance(_lobbyType, "GetData", typeof(string));
                _setData = FindInstance(_lobbyType, "SetData", typeof(string), typeof(string));
                _refresh = FindInstance(_lobbyType, "Refresh", Type.EmptyTypes);

                if (_matchmakingType != null)
                {
                    _requestLobbyData = FindStatic(_matchmakingType, "RequestLobbyData", 1);

                    // 兜底：Lobby 实例造不出来时，直接调 SteamMatchmaking 上的静态版本。
                    if (_getData == null) _getDataStatic = FindStaticByName(_matchmakingType, "GetLobbyData", 2);
                    if (_setData == null) _setDataStatic = FindStaticByName(_matchmakingType, "SetLobbyData", 3);
                }

                Type lobbyIdType = _lobbyIdField != null ? _lobbyIdField.FieldType
                    : (_lobbyIdProperty != null ? _lobbyIdProperty.PropertyType
                    : (_getDataStatic != null ? _getDataStatic.GetParameters()[0].ParameterType : null));

                if (lobbyIdType != null)
                {
                    _steamIdType = lobbyIdType;
                    _steamIdCtor = lobbyIdType.GetConstructor(new[] { typeof(ulong) });
                    if (_steamIdCtor == null) _steamIdFromUlong = FindImplicit(lobbyIdType, typeof(ulong));
                }

                var note = new StringBuilder();
                note.Append("Steam 大厅: Lobby=").Append(_lobbyType != null ? "有" : "无")
                    .Append(" 大厅号字段=").Append(_lobbyIdField != null ? "有" : (_lobbyIdProperty != null ? "属性" : "无"))
                    .Append(" 造SteamId=").Append(_steamIdCtor != null || _steamIdFromUlong != null ? "有" : "无")
                    .Append(" GetData=").Append(_getData != null ? "实例" : (_getDataStatic != null ? "静态" : "无"))
                    .Append(" SetData=").Append(_setData != null ? "实例" : (_setDataStatic != null ? "静态" : "无"))
                    .Append(" Refresh=").Append(_refresh != null ? "有" : "无")
                    .Append(" RequestLobbyData=").Append(_requestLobbyData != null ? "有" : "无");
                Note(note.ToString());

                _resolveFailed = _getData == null && _getDataStatic == null
                                 && _setData == null && _setDataStatic == null;
                return !_resolveFailed;
            }
            catch (Exception e)
            {
                _resolveFailed = true;
                Note("Steam 大厅: 探测失败 " + Describe(e));
                return false;
            }
        }

        private static MethodInfo FindInstance(Type type, string name, params Type[] parameters)
        {
            foreach (MethodInfo m in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (m.Name != name) continue;
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length != parameters.Length) continue;

                bool ok = true;
                for (int i = 0; i < ps.Length; i++)
                {
                    if (!ps[i].ParameterType.IsAssignableFrom(parameters[i])) { ok = false; break; }
                }
                if (ok) return m;
            }
            return null;
        }

        private static MethodInfo FindStatic(Type type, string name, int parameterCount)
        {
            foreach (MethodInfo m in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (m.Name == name && m.GetParameters().Length == parameterCount) return m;
            }
            return null;
        }

        /// <summary>按名字 + 参数个数找静态方法（SteamMatchmaking.GetLobbyData(SteamId, string) 这种）。</summary>
        private static MethodInfo FindStaticByName(Type type, string name, int parameterCount)
        {
            if (type == null) return null;

            foreach (MethodInfo m in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (m.Name == name && m.GetParameters().Length == parameterCount) return m;
            }
            return null;
        }

        private static MethodInfo FindImplicit(Type type, Type from)
        {
            foreach (MethodInfo m in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (m.Name != "op_Implicit") continue;
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType == from && m.ReturnType == type) return m;
            }
            return null;
        }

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

            // 兜底：按短名找（IL2CPP 里命名空间可能与 NuGet 版不同）
            string shortName = fullName.Substring(fullName.LastIndexOf('.') + 1);
            for (int i = 0; i < asms.Length; i++)
            {
                Type[] types;
                try { types = asms[i].GetTypes(); } catch { continue; }
                for (int j = 0; j < types.Length; j++)
                {
                    if (types[j] != null && types[j].Name == shortName && types[j].Namespace != null
                        && types[j].Namespace.StartsWith("Steamworks", StringComparison.Ordinal))
                        return types[j];
                }
            }

            return null;
        }

        private static string Describe(Exception e)
        {
            Exception inner = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
            return inner.GetType().Name + " " + inner.Message;
        }

        private const string LogPrefix = "Steam 大厅: ";

        [System.Diagnostics.Conditional("DEBUG")]
        private static void Note(string message)
        {
            if (_logBudget <= 0 || string.IsNullOrEmpty(message)) return;
            _logBudget--;

            string body = message.StartsWith(LogPrefix, StringComparison.Ordinal)
                ? message.Substring(LogPrefix.Length)
                : message;
            RoomNameRelay.AppendLog(LogPrefix + body);
        }
    }
}
