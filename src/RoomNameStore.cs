using System.Collections.Generic;
using System.Globalization;
using CesiumLoader.SDK.Configuration;

namespace RoomTitle.Modules.CustomRoom
{
    /// <summary>
    /// 自定义房名的本机持久化：写进 mod 的 config.json（键 <c>customRoom.name.{房间号}</c>）。
    ///
    /// 这一版不接服务器，房名只在开房这台机器上生效：房间设置里填了、点「确定」之后，
    /// 本机的房间列表会给这个房间号清掉标签、写上房名；重启游戏仍然在。
    /// 别人看不到（要别人也看到得等之后接上传/下载）。
    /// </summary>
    internal sealed class RoomNameStore
    {
        internal const string NamePrefix = "customRoom.name.";
        internal const string LatestIdKey = "customRoom.latestRoomId";
        internal const string LatestNameKey = "customRoom.latestName";

        /// <summary>房名长度上限（游戏里也按这个限制输入）。</summary>
        internal const int MaxLength = 12;

        private readonly ModConfig _config;
        private readonly Dictionary<long, string> _names = new Dictionary<long, string>();

        internal RoomNameStore(ModConfig config)
        {
            _config = config;
            Reload();
        }

        /// <summary>最近一次保存的房名；房间列表的外观测试拿它贴到随机一张卡片上。</summary>
        internal string LatestName { get; private set; }

        internal int Count { get { return _names.Count; } }

        /// <summary>从 config.json 重新读一遍（热重载/手改文件都会走到这里）。</summary>
        internal void Reload()
        {
            _names.Clear();
            LatestName = string.Empty;

            ModConfig cfg = _config;
            if (cfg == null) return;

            try
            {
                foreach (KeyValuePair<string, object> pair in cfg.All)
                {
                    if (pair.Key == null) continue;
                    if (!pair.Key.StartsWith(NamePrefix, System.StringComparison.Ordinal)) continue;

                    string value = pair.Value as string;
                    if (string.IsNullOrEmpty(value)) continue;

                    long id;
                    if (!long.TryParse(pair.Key.Substring(NamePrefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out id)) continue;
                    _names[id] = value.Trim();
                }

                LatestName = cfg.GetString(LatestNameKey, string.Empty) ?? string.Empty;
            }
            catch
            {
            }
        }

        /// <summary>取某个房间号上的自定义房名；没有返回空串。</summary>
        internal string Get(long roomId)
        {
            if (roomId <= 0) return string.Empty;

            string name;
            return _names.TryGetValue(roomId, out name) && name != null ? name : string.Empty;
        }

        /// <summary>保存（空房名 = 恢复默认房间名，把记录删掉）。</summary>
        internal bool Save(long roomId, string name)
        {
            if (roomId <= 0 || _config == null) return false;

            name = Normalize(name);
            if (!RelayRooms.Allowed(name)) return false;
            string key = NamePrefix + roomId.ToString(CultureInfo.InvariantCulture);

            if (name.Length == 0)
            {
                _names.Remove(roomId);
                _config.Remove(key);
                _config.Remove(LatestIdKey);
                _config.Remove(LatestNameKey);
                LatestName = string.Empty;
                _config.Save();
                return true;
            }

            _names[roomId] = name;
            _config.Set(key, name);
            _config.Set(LatestIdKey, roomId.ToString(CultureInfo.InvariantCulture));
            _config.Set(LatestNameKey, name);
            LatestName = name;
            _config.Save();
            return true;
        }

        /// <summary>
        /// 只记「下次开房用的房名」：创建房间面板里还没有房间号，先存在这里，
        /// 开房请求（CreateRoomC2S.Name）由 <see cref="RoomNameRelay"/> 从这里取。
        /// </summary>
        internal bool SaveLatest(string name)
        {
            if (_config == null) return false;

            name = Normalize(name);
            if (!RelayRooms.Allowed(name)) return false;

            if (name.Length == 0)
            {
                _config.Remove(LatestIdKey);
                _config.Remove(LatestNameKey);
                LatestName = string.Empty;
                _config.Save();
                return true;
            }

            _config.Set(LatestNameKey, name);
            LatestName = name;
            _config.Save();
            return true;
        }

        /// <summary>去掉首尾空白并截到 <see cref="MaxLength"/> 个字。</summary>
        internal static string Normalize(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;

            string text = name.Trim();
            if (text.Length > MaxLength) text = text.Substring(0, MaxLength);
            return text;
        }
    }
}
