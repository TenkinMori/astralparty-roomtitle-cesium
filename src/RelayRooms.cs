using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Core;
using Tools;
using UnityEngine;

namespace RoomTitle.Modules.CustomRoom
{
    /// <summary>
    /// 自定义房名的中转通道（客户端）。
    ///
    /// 游戏服务端不会把 CreateRoomC2S.Name 回填进房间列表，Steam 大厅又只有装了模组的人看得见，
    /// 所以自己搭一个小服务端（见 server/README.md）：房主把「房间号 → 房名」上传，
    /// 别人开列表时把这一页的房间号发过去问一次，拿回房名写卡片。
    ///
    /// HTTP 走游戏自己的 Core.WebServerManager.UnityWebRequestPost（协程 + UnityWebRequest），
    /// 不用反射、也不用往 IL2CPP 里塞 HttpWebRequest。协议是纯文本，没有 JSON 依赖：
    ///   POST /api/publish  每行 "房间号|base64(房名)"
    ///   POST /api/query    逗号分隔房间号 → 首行条数，之后每行 "房间号|base64(房名)"
    /// </summary>
    internal static class RelayRooms
    {
        internal const string UrlKey = "customRoom.relayUrl";
        internal const string EnabledKey = "customRoom.relayEnabled";
        internal const string DefaultUrl = "";

        private const string PublishPath = "/api/publish";
        private const string QueryPath = "/api/query";

        private const float IntervalSeconds = 2f;
        private const float RequestTimeoutSeconds = 8f;
        private const int MaxQueryIds = 60;

        private static readonly Dictionary<long, string> Pending = new Dictionary<long, string>();
        private static readonly Dictionary<long, string> Sent = new Dictionary<long, string>();
        private static readonly Dictionary<long, string> Names = new Dictionary<long, string>();
        private static readonly List<long> QueryQueue = new List<long>();
        private static readonly HashSet<long> Queued = new HashSet<long>();

        private static string _url = DefaultUrl;
        private static bool _busy;
        private static float _busySince;
        private static float _nextAt;
        private static int _failures;
        private static float _lastNoNameAt = -999f;
        private static string _pendingLog;

        private static bool _enabled = true;
        private static int _generation;
        internal static bool Enabled
        {
            get => _enabled && _url.Length > 0;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                ResetRelay();
            }
        }

        private static void ResetRelay()
        {
            _generation++;
            Approved.Clear();
            _busy = false;
            Names.Clear();
            Sent.Clear();
            Pending.Clear();
            QueryQueue.Clear();
            Queued.Clear();
            _nextAt = 0f;
        }

        /// <summary>中转服务器地址，由控制器从配置里读出来。</summary>
        internal static string Url
        {
            get { return _url; }
            set
            {
                string next = NormalizeUrl(value);
                if (string.Equals(next, _url, StringComparison.Ordinal)) return;
                _url = next;
                ResetRelay();
                Note("房名中转: 服务器地址改成 " + _url);
            }
        }

        private static readonly HashSet<string> Approved = new HashSet<string>(StringComparer.Ordinal);
        internal static bool Allowed(string name) => string.IsNullOrEmpty(name) || (Enabled && Approved.Contains(name));

        internal static void CheckName(string name, Action<string> done)
        {
            if (name.Length == 0) { done("OK"); return; }
            if (!Enabled) { done("UNCONFIGURED"); return; }
            try
            {
                StartRequest(_url + "/api/check", Encode(name), text => done((text ?? "").Trim()));
            }
            catch { done("UNAVAILABLE"); }
        }

        internal static void Accept(string name)
        {
            if (Enabled && name.Length > 0) Approved.Add(name);
        }

        internal static int KnownCount { get { return Names.Count; } }

        /// <summary>本机保存了房名：排进上传队列（空串表示把这个房间的房名删掉）。</summary>
        internal static void Publish(long roomId, string name)
        {
            if (!Enabled || roomId <= 0) return;

            var game = SimpleSingletonProvider<GameLogic.GameLogicManager>.inst;
            var room = game?.room?.curRoomInfo;
            if (room == null || room.Id != roomId || game.account == null ||
                room.MasterId <= 0 || room.MasterId != game.account.GetPlayerID()) return;
            string clean = RoomNameStore.Normalize(name);
            if (!Allowed(clean)) return;
            string previous;
            if (Sent.TryGetValue(roomId, out previous) && string.Equals(previous, clean, StringComparison.Ordinal)) return;

            Pending[roomId] = clean;
        }

        /// <summary>房间里改名后立刻推一次，不等下一个轮询周期。</summary>
        internal static void FlushNow()
        {
            _nextAt = 0f;
        }

        /// <summary>列表这一页有这些房间，问一下服务器有没有房名。</summary>
        internal static void RequestQuery(long roomId)
        {
            if (!Enabled || roomId <= 0) return;
            if (Queued.Contains(roomId)) return;
            // 允许后续轮询取回改名、清空或审核撤回的结果。
            if (QueryQueue.Count >= 240) return;
            if (Names.Count > 4096) Names.Clear();

            QueryQueue.Add(roomId);
            Queued.Add(roomId);
        }

        internal static string Peek(long roomId)
        {
            string name;
            return Names.TryGetValue(roomId, out name) ? name : null;
        }

        internal static void Tick()
        {
            if (!Enabled)
            {
                if (Pending.Count > 0) Pending.Clear();
                return;
            }

            float now = Time.realtimeSinceStartup;

            if (_busy)
            {
                if (now - _busySince < RequestTimeoutSeconds) return;
                _busy = false;
                RoomLog.WarnOnce("房名中转: 上一次请求", "房名中转: 上一次请求 " + RequestTimeoutSeconds.ToString("0") + " 秒没回音（服务器没开或地址不对），跳过");
            }

            if (now < _nextAt) return;
            _nextAt = now + IntervalSeconds;

            if (Pending.Count > 0)
            {
                SendPublish();
                return;
            }

            if (QueryQueue.Count > 0) SendQuery();
        }

        private static void SendPublish()
        {
            StringBuilder body = new StringBuilder();
            List<KeyValuePair<long, string>> batch = new List<KeyValuePair<long, string>>(Pending);
            foreach (KeyValuePair<long, string> pair in batch)
            {
                body.Append(pair.Key).Append('|').Append(Encode(pair.Value)).Append('\n');
            }

            Begin();
            try
            {
                StartRequest(_url + PublishPath, body.ToString(), delegate(string text) { OnPublish(batch, text); });
            }
            catch (Exception e)
            {
                Fail("上传失败: " + Describe(e));
            }
        }

        private static void OnPublish(List<KeyValuePair<long, string>> batch, string text)
        {
            _busy = false;
            _failures = 0;

            if (text != null && text.StartsWith("OK", StringComparison.Ordinal))
            {
                int saved = 0;
                foreach (KeyValuePair<long, string> pair in batch)
                {
                    string current;
                    if (!Pending.TryGetValue(pair.Key, out current)) continue;
                    if (!string.Equals(current, pair.Value, StringComparison.Ordinal)) continue;

                    Pending.Remove(pair.Key);
                    Sent[pair.Key] = pair.Value;
                    if (current.Length > 0) Names[pair.Key] = current;
                    else Names.Remove(pair.Key);
                    saved++;
                }

                Note("房名中转: 已上传 " + saved + " 条房名（" + _url + "）");
                return;
            }

            if (text != null && (text.StartsWith("ERR SENSITIVE") || text.StartsWith("ERR INVALID")))
            {
                foreach (var pair in batch)
                {
                    if (Pending.TryGetValue(pair.Key, out var current) && current == pair.Value)
                        Pending.Remove(pair.Key);
                    Approved.Remove(pair.Value);
                }
                RoomNameSettingBlock.Tip("中转服务拒绝了房名，请修改后重新确认。");
                return;
            }
            Note("房名中转: 服务器回了看不懂的内容: " + Clip(text));
        }

        private static void SendQuery()
        {
            List<long> batch = new List<long>();
            for (int i = 0; i < QueryQueue.Count && batch.Count < MaxQueryIds; i++)
            {
                batch.Add(QueryQueue[i]);
            }

            QueryQueue.RemoveRange(0, batch.Count);
            foreach (long id in batch) Queued.Remove(id);

            StringBuilder body = new StringBuilder();
            for (int i = 0; i < batch.Count; i++)
            {
                if (i > 0) body.Append(',');
                body.Append(batch[i]);
            }

            Begin();
            try
            {
                StartRequest(_url + QueryPath, body.ToString(), delegate(string text) { OnQuery(batch, text); });
            }
            catch (Exception e)
            {
                Fail("查询失败: " + Describe(e));
            }
        }

        private static void OnQuery(List<long> batch, string text)
        {
            _busy = false;
            _failures = 0;

            if (string.IsNullOrEmpty(text))
            {
                Note("房名中转: 查询没有返回内容（" + _url + "）");
                return;
            }

            int known = 0;
            int lineIndex = 0;
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;
                lineIndex++;
                if (lineIndex == 1) continue; // 首行是条数

                int bar = line.IndexOf('|');
                if (bar <= 0) continue;

                long roomId;
                if (!long.TryParse(line.Substring(0, bar), out roomId)) continue;

                string name = RoomNameStore.Normalize(Decode(line.Substring(bar + 1)));
                if (name.Length == 0) { Names.Remove(roomId); continue; }

                Names[roomId] = name;
                known++;
            }

            if (known > 0) Note("房名中转: 拉回 " + known + " 个房名（问 " + batch.Count + " 个房间，" + _url + "）");
            else NoteLow("房名中转: 问 " + batch.Count + " 个房间，服务器上没有房名（" + _url + "）");
        }

        private static void StartRequest(string url, string body, Action<string> callback)
        {
            WebServerManager server = WebServerManager.inst;
            if (server == null)
            {
                Fail("游戏没有 WebServerManager 实例");
                return;
            }

            int generation = _generation;
            IEnumerator routine = server.UnityWebRequestPost(url, body, text =>
            {
                if (generation == _generation && Enabled) callback(text);
            });
            MonoSingletonProvider<CoroutineManager>.inst.CreateCoroutine(routine).Start();
        }

        private static void Begin()
        {
            _busy = true;
            _busySince = Time.realtimeSinceStartup;
        }

        private static void Fail(string message)
        {
            _busy = false;
            _failures++;
            if (_failures <= 3 || _failures % 30 == 0) Note("房名中转: " + message);
        }

        private static string Describe(Exception e)
        {
            Exception inner = e;
            while (inner.InnerException != null) inner = inner.InnerException;
            return inner.GetType().Name + " " + inner.Message;
        }

        private static string Encode(string text)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text ?? string.Empty));
        }

        private static string Decode(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(text)); }
            catch { return string.Empty; }
        }

        private static string Clip(string text)
        {
            if (string.IsNullOrEmpty(text)) return "(空)";
            string one = text.Replace("\r", " ").Replace("\n", " ").Trim();
            return one.Length <= 80 ? one : one.Substring(0, 80) + "…";
        }

        private static string NormalizeUrl(string value)
        {
            string url = (value ?? string.Empty).Trim();
            if (url.Length == 0) return DefaultUrl;
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                url = "http://" + url;
            }
            return url.TrimEnd('/');
        }

        [System.Diagnostics.Conditional("DEBUG")]
        private static void Note(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            _pendingLog = _pendingLog == null ? message : _pendingLog + " | " + message;
        }

        /// <summary>「服务器上没有房名」这种每 2 秒都会来的话，30 秒最多打一条，别把日志刷穿。</summary>
        [System.Diagnostics.Conditional("DEBUG")]
        private static void NoteLow(string message)
        {
            if (string.IsNullOrEmpty(message)) return;

            float now = Time.realtimeSinceStartup;
            if (now - _lastNoNameAt < 30f) return;
            _lastNoNameAt = now;
            Note(message);
        }

        internal static string TakePendingLog()
        {
            string text = _pendingLog;
            _pendingLog = null;
            return text;
        }
    }
}
