using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using CesiumLoader.SDK.Configuration;
using Tools;
using UnityEngine;

namespace RoomTitle.Modules.CustomRoom
{
    /// <summary>
    /// 自定义房名的中转通道（客户端）。
    ///
    /// 协议策略（由 <c>customRoom.relayProtocol</c> 控制，默认 <c>auto</c>）：
    /// - 优先使用结构化 JSON v1 接口（<c>/api/roomtitle/v1/check|publish|query</c>，基于 SDK 内置 <c>CesiumJson</c>），
    ///   支持自动区服隔离（CN / INT）、逐条拒绝原因反馈与服务 TTL 对齐；
    /// - 若目标服务器返回 404/405（例如自建的 OptiRelay 纯文本服务端），自动无感降级为纯文本兼容协议
    ///   （<c>/api/check|publish|query</c>），并携带 <c>X-RoomTitle-Region</c> 请求头。
    /// </summary>
    internal static class RelayRooms
    {
        internal const string UrlKey = "customRoom.relayUrl";
        internal const string EnabledKey = "customRoom.relayEnabled";
        internal const string ProtocolKey = "customRoom.relayProtocol";
        internal const string RegionKey = "customRoom.relayRegion";

        internal const string DefaultUrl = "https://rt.hiynet.com";
        internal const string DefaultProtocol = "auto";
        internal const string DefaultRegion = "auto";

        private const string ModVersion = "1.2.1";
        private const string UserAgentValue = "AstralParty.Toys Mod/" + ModVersion + " (RoomTitle)";

        private const string V1CheckPath = "/api/roomtitle/v1/check";
        private const string V1PublishPath = "/api/roomtitle/v1/publish";
        private const string V1QueryPath = "/api/roomtitle/v1/query";

        private const string LegacyCheckPath = "/api/check";
        private const string LegacyPublishPath = "/api/publish";
        private const string LegacyQueryPath = "/api/query";

        private const double BaseIntervalSeconds = 2.0;
        private const double RequestTimeoutSeconds = 8.0;
        private const double QueryRoomCooldownSeconds = 6.0;
        private const double HostHeartbeatSeconds = 600.0;
        private const double MaxBackoffSeconds = 60.0;
        private const int MaxQueryIds = 60;

        private enum ProtocolMode
        {
            Auto = 0,
            V1 = 1,
            Legacy = 2,
        }

        private static readonly Dictionary<long, string> Pending = new Dictionary<long, string>();
        private static readonly Dictionary<long, string> Sent = new Dictionary<long, string>();
        private static readonly Dictionary<long, DateTime> SentAtUtc = new Dictionary<long, DateTime>();
        private static readonly Dictionary<long, string> Names = new Dictionary<long, string>();
        private static readonly Dictionary<long, DateTime> QueriedAtUtc = new Dictionary<long, DateTime>();
        private static readonly List<long> QueryQueue = new List<long>();
        private static readonly HashSet<long> Queued = new HashSet<long>();
        private static readonly HashSet<string> Approved = new HashSet<string>(StringComparer.Ordinal);

        private static string _url = DefaultUrl;
        private static ProtocolMode _configuredProtocol = ProtocolMode.Auto;
        private static bool _useLegacyFallback;
        private static string _regionOverride = string.Empty;

        private static bool _busy;
        private static DateTime _busySinceUtc;
        private static DateTime _nextAtUtc = DateTime.MinValue;
        private static int _failures;
        private static DateTime _lastNoNameAtUtc = DateTime.MinValue;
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

        internal static string Url
        {
            get => _url;
            set
            {
                string next = NormalizeUrl(value);
                if (string.Equals(next, _url, StringComparison.Ordinal)) return;
                _url = next;
                ResetRelay();
                Note("房名中转: 服务器地址改成 " + _url);
            }
        }

        internal static string Protocol
        {
            get => _configuredProtocol == ProtocolMode.V1 ? "v1" : _configuredProtocol == ProtocolMode.Legacy ? "legacy" : "auto";
            set
            {
                ProtocolMode next = ParseProtocol(value);
                if (_configuredProtocol == next) return;
                _configuredProtocol = next;
                ResetRelay();
                Note("房名中转: 协议模式改成 " + Protocol);
            }
        }

        internal static string RegionOverride
        {
            get => _regionOverride.Length == 0 ? "auto" : _regionOverride;
            set
            {
                string next = GameRegionDetector.Normalize(value);
                if (string.Equals(next, _regionOverride, StringComparison.Ordinal)) return;
                _regionOverride = next;
                ResetRelay();
                Note("房名中转: 区服设置改成 " + RegionOverride);
            }
        }

        internal static string EffectiveRegion =>
            _regionOverride.Length > 0 ? _regionOverride : GameRegionDetector.Detect();

        private static bool UseJsonV1 =>
            _configuredProtocol == ProtocolMode.V1 || (_configuredProtocol == ProtocolMode.Auto && !_useLegacyFallback);

        private static void ResetRelay()
        {
            _generation++;
            _useLegacyFallback = false;
            Approved.Clear();
            _busy = false;
            _failures = 0;
            Names.Clear();
            Sent.Clear();
            SentAtUtc.Clear();
            QueriedAtUtc.Clear();
            Pending.Clear();
            QueryQueue.Clear();
            Queued.Clear();
            _nextAtUtc = DateTime.MinValue;
        }

        internal static bool Allowed(string name) => string.IsNullOrEmpty(name) || (Enabled && Approved.Contains(name));

        internal static void Accept(string name)
        {
            if (Enabled && !string.IsNullOrEmpty(name)) Approved.Add(name);
        }

        internal static int KnownCount => Names.Count;

        /// <summary>
        /// 审核候选房名（在房主点击「确定」时触发）。
        /// 回调返回 <c>OK</c> / <c>ERR SENSITIVE</c> / <c>ERR SENSITIVE:&lt;详细原因&gt;</c> / <c>ERR INVALID</c> / <c>UNCONFIGURED</c> / <c>UNAVAILABLE</c>。
        /// </summary>
        internal static void CheckName(string name, Action<string> done)
        {
            if (string.IsNullOrEmpty(name)) { done("OK"); return; }
            if (!Enabled) { done("UNCONFIGURED"); return; }

            int generation = _generation;
            string region = EffectiveRegion;

            if (UseJsonV1)
            {
                string payload = CesiumJson.Serialize(new Dictionary<string, object>
                {
                    { "region", region },
                    { "name", name },
                });

                bool started = RelayHttpClient.Post(
                    _url + V1CheckPath,
                    payload,
                    "application/json; charset=utf-8",
                    BuildHeaders(region),
                    (int)RequestTimeoutSeconds,
                    res =>
                    {
                        if (generation != _generation || !Enabled) return;
                        if (ShouldFallbackToLegacy(res))
                        {
                            SwitchToLegacyFallback("check");
                            CheckNameLegacy(name, region, generation, done);
                            return;
                        }
                        done(ParseV1CheckResult(res));
                    });

                if (!started) done("UNAVAILABLE");
                return;
            }

            CheckNameLegacy(name, region, generation, done);
        }

        private static void CheckNameLegacy(string name, string region, int generation, Action<string> done)
        {
            bool started = RelayHttpClient.Post(
                _url + LegacyCheckPath,
                Encode(name),
                "text/plain; charset=utf-8",
                BuildHeaders(region),
                (int)RequestTimeoutSeconds,
                res =>
                {
                    if (generation != _generation || !Enabled) return;
                    if (res == null || res.NetworkError || !res.IsSuccessStatus)
                    {
                        done("UNAVAILABLE");
                        return;
                    }
                    done((res.Body ?? string.Empty).Trim());
                });

            if (!started) done("UNAVAILABLE");
        }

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
            if (Sent.TryGetValue(roomId, out previous) && string.Equals(previous, clean, StringComparison.Ordinal))
            {
                // 若房主长时间停留在房内且房名非空，定期心跳续期一次，避免服务端重启或 TTL 过期后丢失。
                if (clean.Length == 0) return;
                DateTime lastSent;
                if (SentAtUtc.TryGetValue(roomId, out lastSent) && (DateTime.UtcNow - lastSent).TotalSeconds < HostHeartbeatSeconds)
                {
                    return;
                }
            }

            Pending[roomId] = clean;
        }

        /// <summary>房间里改名后立刻推一次，不等下一个轮询周期。</summary>
        internal static void FlushNow()
        {
            _nextAtUtc = DateTime.MinValue;
        }

        /// <summary>列表这一页有这些房间，按冷却周期问一下服务器当前房名。</summary>
        internal static void RequestQuery(long roomId)
        {
            if (!Enabled || roomId <= 0) return;
            if (Queued.Contains(roomId)) return;

            DateTime lastQueried;
            if (QueriedAtUtc.TryGetValue(roomId, out lastQueried)
                && (DateTime.UtcNow - lastQueried).TotalSeconds < QueryRoomCooldownSeconds)
            {
                return;
            }

            if (QueryQueue.Count >= 240) return;
            if (Names.Count > 4096) Names.Clear();
            if (QueriedAtUtc.Count > 4096) QueriedAtUtc.Clear();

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

            DateTime now = DateTime.UtcNow;

            if (_busy)
            {
                if ((now - _busySinceUtc).TotalSeconds < RequestTimeoutSeconds + 1.0) return;
                _busy = false;
                ScheduleBackoff(0);
                RoomLog.WarnOnce("房名中转: 上一次请求", "房名中转: 上一次请求 " + RequestTimeoutSeconds.ToString("0") + " 秒没回音（服务器没开或地址不对），稍后重试");
            }

            if (now < _nextAtUtc) return;
            _nextAtUtc = now.AddSeconds(BaseIntervalSeconds);

            if (Pending.Count > 0)
            {
                SendPublish();
                return;
            }

            if (QueryQueue.Count > 0) SendQuery();
        }

        // ------------------------------------------------------------ Publish

        private static void SendPublish()
        {
            List<KeyValuePair<long, string>> batch = new List<KeyValuePair<long, string>>(Pending);
            string region = EffectiveRegion;
            int generation = _generation;

            if (UseJsonV1)
            {
                List<Dictionary<string, object>> roomsList = new List<Dictionary<string, object>>(batch.Count);
                foreach (KeyValuePair<long, string> pair in batch)
                {
                    roomsList.Add(new Dictionary<string, object>
                    {
                        { "roomId", pair.Key },
                        { "name", pair.Value ?? string.Empty },
                    });
                }

                string json = CesiumJson.Serialize(new Dictionary<string, object>
                {
                    { "region", region },
                    { "rooms", roomsList },
                });

                Begin();
                bool started = RelayHttpClient.Post(
                    _url + V1PublishPath,
                    json,
                    "application/json; charset=utf-8",
                    BuildHeaders(region),
                    (int)RequestTimeoutSeconds,
                    res =>
                    {
                        if (generation != _generation || !Enabled) return;
                        if (ShouldFallbackToLegacy(res))
                        {
                            _busy = false;
                            SwitchToLegacyFallback("publish");
                            SendPublishLegacy(batch, region, generation);
                            return;
                        }
                        OnPublishV1(batch, res);
                    });

                if (!started) Fail("无法启动房名上传协程");
                return;
            }

            SendPublishLegacy(batch, region, generation);
        }

        private static void SendPublishLegacy(List<KeyValuePair<long, string>> batch, string region, int generation)
        {
            StringBuilder body = new StringBuilder();
            foreach (KeyValuePair<long, string> pair in batch)
            {
                body.Append(pair.Key).Append('|').Append(Encode(pair.Value)).Append('\n');
            }

            Begin();
            bool started = RelayHttpClient.Post(
                _url + LegacyPublishPath,
                body.ToString(),
                "text/plain; charset=utf-8",
                BuildHeaders(region),
                (int)RequestTimeoutSeconds,
                res =>
                {
                    if (generation != _generation || !Enabled) return;
                    OnPublishLegacy(batch, res);
                });

            if (!started) Fail("无法启动房名上传协程");
        }

        private static void OnPublishV1(List<KeyValuePair<long, string>> batch, RelayHttpResponse res)
        {
            _busy = false;

            if (res == null || res.NetworkError || !res.IsSuccessStatus)
            {
                HandleFailure("上传失败", res);
                return;
            }

            _failures = 0;

            object parsed;
            if (!CesiumJson.TryDeserialize(res.Body, out parsed) || !(parsed is IDictionary root))
            {
                Note("房名中转: JSON v1 响应格式异常: " + Clip(res.Body));
                return;
            }

            DateTime now = DateTime.UtcNow;
            int saved = 0;
            string rejectedReason = null;

            IList results = root["results"] as IList;
            if (results != null)
            {
                for (int i = 0; i < results.Count; i++)
                {
                    IDictionary item = results[i] as IDictionary;
                    if (item == null) continue;

                    long roomId = ReadLong(item, "roomId");
                    string status = ReadString(item, "status");
                    if (roomId <= 0) continue;

                    string expected = null;
                    for (int j = 0; j < batch.Count; j++)
                    {
                        if (batch[j].Key == roomId) { expected = batch[j].Value; break; }
                    }
                    if (expected == null) continue;

                    string current;
                    bool stillPending = Pending.TryGetValue(roomId, out current) && string.Equals(current, expected, StringComparison.Ordinal);

                    if (status == "accepted" || status == "removed")
                    {
                        if (stillPending) Pending.Remove(roomId);
                        Sent[roomId] = expected;
                        SentAtUtc[roomId] = now;
                        if (status == "accepted" && expected.Length > 0) Names[roomId] = expected;
                        else Names.Remove(roomId);
                        saved++;
                    }
                    else if (status == "rejected" || status == "invalid")
                    {
                        if (stillPending) Pending.Remove(roomId);
                        Approved.Remove(expected);
                        string r = ReadString(item, "reason");
                        rejectedReason = !string.IsNullOrEmpty(r) ? r : "中转服务拒绝了房名，请修改后重新确认。";
                    }
                    else if (status == "ownership_locked")
                    {
                        if (stillPending) Pending.Remove(roomId);
                        Note("房名中转: 房间 " + roomId + " 处于原发布者短时锁定保护期");
                    }
                }
            }

            if (!string.IsNullOrEmpty(rejectedReason))
            {
                RoomNameSettingBlock.Tip(rejectedReason);
            }
            else if (saved > 0)
            {
                Note("房名中转(v1): 已同步 " + saved + " 条房名（" + _url + "，" + EffectiveRegion + "）");
            }
        }

        private static void OnPublishLegacy(List<KeyValuePair<long, string>> batch, RelayHttpResponse res)
        {
            _busy = false;

            if (res == null || res.NetworkError || !res.IsSuccessStatus)
            {
                HandleFailure("上传失败", res);
                return;
            }

            _failures = 0;
            string text = res.Body;

            if (text != null && text.StartsWith("OK", StringComparison.Ordinal))
            {
                DateTime now = DateTime.UtcNow;
                int saved = 0;
                foreach (KeyValuePair<long, string> pair in batch)
                {
                    string current;
                    if (!Pending.TryGetValue(pair.Key, out current)) continue;
                    if (!string.Equals(current, pair.Value, StringComparison.Ordinal)) continue;

                    Pending.Remove(pair.Key);
                    Sent[pair.Key] = pair.Value;
                    SentAtUtc[pair.Key] = now;
                    if (current.Length > 0) Names[pair.Key] = current;
                    else Names.Remove(pair.Key);
                    saved++;
                }

                Note("房名中转: 已上传 " + saved + " 条房名（" + _url + "）");
                return;
            }

            if (text != null && (text.StartsWith("ERR SENSITIVE", StringComparison.Ordinal) || text.StartsWith("ERR INVALID", StringComparison.Ordinal)))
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

        // ------------------------------------------------------------ Query

        private static void SendQuery()
        {
            List<long> batch = new List<long>();
            for (int i = 0; i < QueryQueue.Count && batch.Count < MaxQueryIds; i++)
            {
                batch.Add(QueryQueue[i]);
            }

            QueryQueue.RemoveRange(0, batch.Count);
            DateTime now = DateTime.UtcNow;
            foreach (long id in batch)
            {
                Queued.Remove(id);
                QueriedAtUtc[id] = now;
            }

            string region = EffectiveRegion;
            int generation = _generation;

            if (UseJsonV1)
            {
                string json = CesiumJson.Serialize(new Dictionary<string, object>
                {
                    { "region", region },
                    { "roomIds", batch },
                });

                Begin();
                bool started = RelayHttpClient.Post(
                    _url + V1QueryPath,
                    json,
                    "application/json; charset=utf-8",
                    BuildHeaders(region),
                    (int)RequestTimeoutSeconds,
                    res =>
                    {
                        if (generation != _generation || !Enabled) return;
                        if (ShouldFallbackToLegacy(res))
                        {
                            _busy = false;
                            SwitchToLegacyFallback("query");
                            SendQueryLegacy(batch, region, generation);
                            return;
                        }
                        OnQueryV1(batch, res);
                    });

                if (!started) Fail("无法启动房名查询协程");
                return;
            }

            SendQueryLegacy(batch, region, generation);
        }

        private static void SendQueryLegacy(List<long> batch, string region, int generation)
        {
            StringBuilder body = new StringBuilder();
            for (int i = 0; i < batch.Count; i++)
            {
                if (i > 0) body.Append(',');
                body.Append(batch[i]);
            }

            Begin();
            bool started = RelayHttpClient.Post(
                _url + LegacyQueryPath,
                body.ToString(),
                "text/plain; charset=utf-8",
                BuildHeaders(region),
                (int)RequestTimeoutSeconds,
                res =>
                {
                    if (generation != _generation || !Enabled) return;
                    OnQueryLegacy(batch, res);
                });

            if (!started) Fail("无法启动房名查询协程");
        }

        private static void OnQueryV1(List<long> batch, RelayHttpResponse res)
        {
            _busy = false;

            if (res == null || res.NetworkError || !res.IsSuccessStatus)
            {
                HandleFailure("查询失败", res);
                return;
            }

            _failures = 0;

            object parsed;
            if (!CesiumJson.TryDeserialize(res.Body, out parsed) || !(parsed is IDictionary root))
            {
                Note("房名中转: 查询 JSON 响应格式异常: " + Clip(res.Body));
                return;
            }

            HashSet<long> found = new HashSet<long>();
            int known = 0;
            IList rooms = root["rooms"] as IList;
            if (rooms != null)
            {
                for (int i = 0; i < rooms.Count; i++)
                {
                    IDictionary item = rooms[i] as IDictionary;
                    if (item == null) continue;
                    long roomId = ReadLong(item, "roomId");
                    if (roomId <= 0) continue;

                    string name = RoomNameStore.Normalize(ReadString(item, "name"));
                    if (name.Length > 0)
                    {
                        Names[roomId] = name;
                        found.Add(roomId);
                        known++;
                    }
                }
            }

            // 未命中的房间从缓存中移除，及时同步清空或管理端撤回的结果。
            for (int i = 0; i < batch.Count; i++)
            {
                if (!found.Contains(batch[i])) Names.Remove(batch[i]);
            }

            if (known > 0) Note("房名中转(v1): 拉回 " + known + " 个房名（问 " + batch.Count + " 个房间，" + _url + "）");
            else NoteLow("房名中转(v1): 问 " + batch.Count + " 个房间，服务器上没有房名（" + _url + "）");
        }

        private static void OnQueryLegacy(List<long> batch, RelayHttpResponse res)
        {
            _busy = false;

            if (res == null || res.NetworkError || !res.IsSuccessStatus)
            {
                HandleFailure("查询失败", res);
                return;
            }

            _failures = 0;
            string text = res.Body;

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
                if (!long.TryParse(line.Substring(0, bar), NumberStyles.Integer, CultureInfo.InvariantCulture, out roomId)) continue;

                string name = RoomNameStore.Normalize(Decode(line.Substring(bar + 1)));
                if (name.Length == 0) { Names.Remove(roomId); continue; }

                Names[roomId] = name;
                known++;
            }

            if (known > 0) Note("房名中转: 拉回 " + known + " 个房名（问 " + batch.Count + " 个房间，" + _url + "）");
            else NoteLow("房名中转: 问 " + batch.Count + " 个房间，服务器上没有房名（" + _url + "）");
        }

        // ------------------------------------------------------------ Helpers

        private static Dictionary<string, string> BuildHeaders(string region)
        {
            return new Dictionary<string, string>(4)
            {
                { "User-Agent", UserAgentValue },
                { "X-Client-Id", "roomtitle-mod" },
                { "X-Client-Version", ModVersion },
                { "X-RoomTitle-Region", string.IsNullOrEmpty(region) ? "cn" : region },
            };
        }

        private static bool ShouldFallbackToLegacy(RelayHttpResponse res)
        {
            if (_configuredProtocol != ProtocolMode.Auto || _useLegacyFallback || res == null || res.NetworkError) return false;
            return res.StatusCode == 404 || res.StatusCode == 405;
        }

        private static void SwitchToLegacyFallback(string trigger)
        {
            _useLegacyFallback = true;
            Note("房名中转: 目标服务端不支持 JSON v1（" + trigger + " 返回 404/405），自动切换为 OptiRelay 纯文本兼容协议");
        }

        private static string ParseV1CheckResult(RelayHttpResponse res)
        {
            if (res == null || res.NetworkError || !res.IsSuccessStatus) return "UNAVAILABLE";

            object parsed;
            if (!CesiumJson.TryDeserialize(res.Body, out parsed) || !(parsed is IDictionary root))
            {
                return "UNAVAILABLE";
            }

            bool allowed = ReadBool(root, "allowed");
            if (allowed) return "OK";

            string code = ReadString(root, "code");
            string reason = ReadString(root, "reason");
            if (string.Equals(code, "bad_request", StringComparison.OrdinalIgnoreCase))
            {
                return "ERR INVALID";
            }

            return !string.IsNullOrEmpty(reason) ? "ERR SENSITIVE:" + reason : "ERR SENSITIVE";
        }

        private static void HandleFailure(string action, RelayHttpResponse res)
        {
            int retryAfter = ParseRetryAfterSeconds(res?.RetryAfter);
            ScheduleBackoff(retryAfter);

            string detail = res == null ? "空响应"
                : res.NetworkError ? (!string.IsNullOrEmpty(res.ErrorMessage) ? res.ErrorMessage : "网络连接失败")
                : "HTTP " + res.StatusCode.ToString(CultureInfo.InvariantCulture);

            Fail(action + "（" + detail + "）");
        }

        private static void ScheduleBackoff(int retryAfterSeconds)
        {
            _failures++;
            double delay = retryAfterSeconds > 0
                ? Math.Min(retryAfterSeconds, MaxBackoffSeconds)
                : Math.Min(MaxBackoffSeconds, BaseIntervalSeconds * Math.Pow(2.0, Math.Min(_failures, 5)));
            _nextAtUtc = DateTime.UtcNow.AddSeconds(delay);
        }

        private static int ParseRetryAfterSeconds(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            int seconds;
            return int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds) && seconds > 0
                ? seconds
                : 0;
        }

        private static void Begin()
        {
            _busy = true;
            _busySinceUtc = DateTime.UtcNow;
        }

        private static void Fail(string message)
        {
            _busy = false;
            if (_failures <= 3 || _failures % 30 == 0) Note("房名中转: " + message);
        }

        private static ProtocolMode ParseProtocol(string raw)
        {
            string value = (raw ?? string.Empty).Trim().ToLowerInvariant();
            if (value == "v1" || value == "json") return ProtocolMode.V1;
            if (value == "legacy" || value == "text" || value == "optirelay") return ProtocolMode.Legacy;
            return ProtocolMode.Auto;
        }

        private static string ReadString(IDictionary dict, string key)
        {
            if (dict == null || !dict.Contains(key) || dict[key] == null) return string.Empty;
            return Convert.ToString(dict[key], CultureInfo.InvariantCulture) ?? string.Empty;
        }

        private static long ReadLong(IDictionary dict, string key)
        {
            if (dict == null || !dict.Contains(key) || dict[key] == null) return 0L;
            try { return Convert.ToInt64(dict[key], CultureInfo.InvariantCulture); }
            catch { return 0L; }
        }

        private static bool ReadBool(IDictionary dict, string key)
        {
            if (dict == null || !dict.Contains(key) || dict[key] == null) return false;
            if (dict[key] is bool b) return b;
            return string.Equals(Convert.ToString(dict[key], CultureInfo.InvariantCulture), "true", StringComparison.OrdinalIgnoreCase);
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
            if (url.Length == 0) return string.Empty;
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

        /// <summary>「服务器上没有房名」这种频繁消息 30 秒最多打一条，避免刷屏。</summary>
        [System.Diagnostics.Conditional("DEBUG")]
        private static void NoteLow(string message)
        {
            if (string.IsNullOrEmpty(message)) return;

            DateTime now = DateTime.UtcNow;
            if ((now - _lastNoNameAtUtc).TotalSeconds < 30.0) return;
            _lastNoNameAtUtc = now;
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
