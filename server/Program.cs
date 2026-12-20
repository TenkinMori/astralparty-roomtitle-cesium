using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OptiRelay
{
    /// <summary>
    /// OptiEngine 房名中转服务端。
    ///
    /// 游戏里的服务端（party 服务器）不会把 CreateRoomC2S.Name 回填进房间列表，所以
    /// 自定义房名只能靠自己的中转服务：装了 OptiEngine 的客户端把「房间号 → 房名」
    /// 传上来，别人的客户端在房间列表里把它读回去显示。
    ///
    /// 协议刻意做成纯文本，客户端那边不用带 JSON 库：
    ///   POST /api/publish   body 每行一个 "房间号|base64(房名)"，房名为空表示删除
    ///                       响应 "OK 生效条数"
    ///   POST /api/query     body 逗号或换行分隔的房间号
    ///                       响应第一行是条数，之后每行 "房间号|base64(房名)"
    ///   GET  /api/all       所有还有效的房名（同样的格式）
    ///   GET  /health        健康检查
    ///   GET  /              浏览器里能看的房间名清单（调试用）
    ///
    /// 房名落盘到 exe 旁边的 rooms.txt，重启不丢；超过 24 小时没更新的记录自动过期。
    /// </summary>
    internal static class Program
    {
        private const int DefaultPort = 8790;
        private const long TtlSeconds = 24 * 60 * 60;

        private static readonly ConcurrentDictionary<long, Entry> Rooms = new ConcurrentDictionary<long, Entry>();
        private static readonly object SaveLock = new object();

        private static string _storePath;
        private static long _publishCount;
        private static long _queryCount;
        private static long _startedTicks;

        private sealed class Entry
        {
            internal string Name;
            internal long UpdatedAt;
        }

        private static int Main(string[] args)
        {
            int port = DefaultPort;
            bool anyInterface = false;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if ((arg == "--port" || arg == "-p") && i + 1 < args.Length)
                {
                    int.TryParse(args[++i], out port);
                }
                else if (arg == "--any" || arg == "--lan")
                {
                    anyInterface = true;
                }
                else if (arg == "--help" || arg == "-h")
                {
                    Console.WriteLine("用法: OptiRelay [--port 8790] [--any]");
                    return 0;
                }
            }

            if (port <= 0 || port > 65535) port = DefaultPort;

            _startedTicks = Environment.TickCount;
            _storePath = Path.Combine(AppContext.BaseDirectory, "rooms.txt");
            Load();

            string host = anyInterface ? "*" : "127.0.0.1";
            string prefix = "http://" + host + ":" + port + "/";

            HttpListener listener = new HttpListener();
            try
            {
                listener.Prefixes.Add(prefix);
                if (anyInterface) listener.Prefixes.Add("http://localhost:" + port + "/");
                listener.Start();
            }
            catch (Exception e)
            {
                Console.WriteLine("[失败] 监听 " + prefix + " 失败: " + e.GetType().Name + " " + e.Message);
                Console.WriteLine("       端口被占用就换一个: OptiRelay --port 8791");
                return 2;
            }

            Console.WriteLine("[启动] OptiEngine 房名中转服务端");
            Console.WriteLine("       监听   " + prefix);
            Console.WriteLine("       存储   " + _storePath + "（" + Rooms.Count + " 条）");
            Console.WriteLine("       浏览器 http://127.0.0.1:" + port + "/ 可以看到当前所有房名");
            Console.WriteLine("       客户端 config.json: customRoom.relayUrl = \"http://127.0.0.1:" + port + "\"");

            Task.Run(async () =>
            {
                while (listener.IsListening)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await listener.GetContextAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        break;
                    }

                    _ = Task.Run(() => Handle(context));
                }
            });

            // 主线程等 Ctrl+C
            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                try { listener.Stop(); } catch { }
            };

            Console.WriteLine("[就绪] 按 Ctrl+C 结束");
            try
            {
                while (listener.IsListening) Thread.Sleep(250);
            }
            catch
            {
            }

            Save();
            Console.WriteLine("[停止] 已保存 " + Rooms.Count + " 条房名");
            return 0;
        }

        private static void Handle(HttpListenerContext context)
        {
            try
            {
                string path = (context.Request.Url != null ? context.Request.Url.AbsolutePath : "/").ToLowerInvariant();
                string body = ReadBody(context.Request);

                if (path == "/api/publish") Reply(context, Publish(body));
                else if (path == "/api/query") Reply(context, Query(body));
                else if (path == "/api/all") Reply(context, Dump());
                else if (path == "/health") Reply(context, "OK rooms=" + Rooms.Count + " publish=" + Interlocked.Read(ref _publishCount)
                    + " query=" + Interlocked.Read(ref _queryCount) + " uptime=" + (int)((Environment.TickCount - _startedTicks) / 1000) + "s");
                else if (path == "/" || path == "/index.html") ReplyHtml(context, Page());
                else
                {
                    context.Response.StatusCode = 404;
                    Reply(context, "not found");
                }
            }
            catch (Exception e)
            {
                try { Reply(context, "ERR " + e.GetType().Name + " " + e.Message); } catch { }
            }
        }

        private static string ReadBody(HttpListenerRequest request)
        {
            using (StreamReader reader = new StreamReader(request.InputStream, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        private static string Publish(string body)
        {
            int changed = 0;
            foreach (string rawLine in body.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;

                int bar = line.IndexOf('|');
                if (bar <= 0) continue;

                long roomId;
                if (!long.TryParse(line.Substring(0, bar), out roomId) || roomId <= 0) continue;

                string encoded = line.Substring(bar + 1).Trim();
                string name = Decode(encoded);
                name = Clean(name);

                if (name.Length == 0)
                {
                    Entry removed;
                    if (Rooms.TryRemove(roomId, out removed)) changed++;
                    continue;
                }

                Rooms[roomId] = new Entry { Name = name, UpdatedAt = Now() };
                changed++;
            }

            if (changed > 0)
            {
                Purge();
                Save();
                Interlocked.Add(ref _publishCount, changed);
                Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] 上传 " + changed + " 条，当前 " + Rooms.Count + " 条");
            }

            return "OK " + changed;
        }

        private static string Query(string body)
        {
            Purge();
            Interlocked.Increment(ref _queryCount);

            List<long> ids = new List<long>();
            foreach (string token in body.Split(new[] { ',', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                long id;
                if (long.TryParse(token, out id) && id > 0) ids.Add(id);
            }

            StringBuilder builder = new StringBuilder();
            builder.Append(ids.Count).Append('\n');
            foreach (long id in ids)
            {
                Entry entry;
                builder.Append(id).Append('|')
                    .Append(Rooms.TryGetValue(id, out entry) ? Encode(entry.Name) : string.Empty)
                    .Append('\n');
            }

            return builder.ToString();
        }

        private static string Dump()
        {
            Purge();
            List<Entry> entries = Rooms.Values.OrderByDescending(e => e.UpdatedAt).ToList();
            StringBuilder builder = new StringBuilder();
            builder.Append(entries.Count).Append('\n');
            foreach (KeyValuePair<long, Entry> pair in Rooms.OrderByDescending(p => p.Value.UpdatedAt))
            {
                builder.Append(pair.Key).Append('|').Append(Encode(pair.Value.Name)).Append('\n');
            }
            return builder.ToString();
        }

        private static string Page()
        {
            List<KeyValuePair<long, Entry>> rooms = Rooms.OrderByDescending(p => p.Value.UpdatedAt).ToList();
            StringBuilder html = new StringBuilder();
            html.Append("<!doctype html><html lang=\"zh\"><meta charset=\"utf-8\"><title>OptiEngine 房名中转</title>");
            html.Append("<style>body{background:#141218;color:#e6e0e9;font:14px/1.6 'Microsoft YaHei',sans-serif;margin:32px}");
            html.Append("h1{font-size:20px;font-weight:600}code{color:#d0bcff}table{border-collapse:collapse;margin-top:16px}");
            html.Append("td,th{padding:6px 14px;border-bottom:1px solid #36343b;text-align:left}th{color:#cac4d0;font-weight:500}");
            html.Append(".dim{color:#938f99}</style>");
            html.Append("<h1>OptiEngine 房名中转服务端</h1>");
            html.Append("<div class=\"dim\">房间 ").Append(Rooms.Count).Append(" 条 · 上传 ").Append(Interlocked.Read(ref _publishCount))
                .Append(" 次 · 查询 ").Append(Interlocked.Read(ref _queryCount)).Append(" 次 · 已运行 ")
                .Append((int)((Environment.TickCount - _startedTicks) / 1000)).Append(" 秒</div>");
            html.Append("<table><tr><th>房间号</th><th>房名</th><th>更新时间</th></tr>");
            foreach (KeyValuePair<long, Entry> pair in rooms)
            {
                html.Append("<tr><td>").Append(pair.Key).Append("</td><td>").Append(Html(pair.Value.Name)).Append("</td><td class=\"dim\">")
                    .Append(DateTimeOffset.FromUnixTimeSeconds(pair.Value.UpdatedAt).ToLocalTime().ToString("MM-dd HH:mm:ss")).Append("</td></tr>");
            }
            html.Append("</table>");
            if (rooms.Count == 0) html.Append("<p class=\"dim\">还没有人上传房名。进游戏、在房间里改名后点「确定」就会出现在这里。</p>");
            html.Append("<p class=\"dim\">接口：<code>POST /api/publish</code> 每行 <code>房间号|base64(房名)</code>；<code>POST /api/query</code> 逗号分隔房间号；<code>GET /api/all</code>；<code>GET /health</code></p>");
            html.Append("</html>");
            return html.ToString();
        }

        private static string Html(string text)
        {
            return (text ?? string.Empty).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        private static void Reply(HttpListenerContext context, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
            context.Response.StatusCode = 200;
            context.Response.ContentType = "text/plain; charset=utf-8";
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
            context.Response.OutputStream.Close();
        }

        private static void ReplyHtml(HttpListenerContext context, string html)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(html ?? string.Empty);
            context.Response.StatusCode = 200;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
            context.Response.OutputStream.Close();
        }

        private static string Clean(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;

            StringBuilder builder = new StringBuilder(name.Length);
            foreach (char c in name)
            {
                if (c == '\n' || c == '\r' || c == '\t' || c == '|') continue;
                builder.Append(c);
            }

            string result = builder.ToString().Trim();
            if (result.Length > 24) result = result.Substring(0, 24);
            return result;
        }

        private static string Encode(string text)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text ?? string.Empty));
        }

        private static string Decode(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(text)); }
            catch { return text; }
        }

        private static long Now()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        private static void Purge()
        {
            long limit = Now() - TtlSeconds;
            foreach (KeyValuePair<long, Entry> pair in Rooms.ToArray())
            {
                if (pair.Value.UpdatedAt < limit)
                {
                    Entry removed;
                    Rooms.TryRemove(pair.Key, out removed);
                }
            }
        }

        private static void Load()
        {
            try
            {
                if (!File.Exists(_storePath)) return;
                foreach (string line in File.ReadAllLines(_storePath, Encoding.UTF8))
                {
                    if (line.Length == 0) continue;
                    string[] parts = line.Split('|');
                    if (parts.Length < 3) continue;

                    long roomId;
                    long updatedAt;
                    if (!long.TryParse(parts[0], out roomId) || roomId <= 0) continue;
                    if (!long.TryParse(parts[2], out updatedAt)) continue;

                    string name = Clean(Decode(parts[1]));
                    if (name.Length == 0) continue;
                    Rooms[roomId] = new Entry { Name = name, UpdatedAt = updatedAt };
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("[警告] 读取 " + _storePath + " 失败: " + e.Message);
            }
        }

        private static void Save()
        {
            lock (SaveLock)
            {
                try
                {
                    StringBuilder builder = new StringBuilder();
                    foreach (KeyValuePair<long, Entry> pair in Rooms)
                    {
                        builder.Append(pair.Key).Append('|').Append(Encode(pair.Value.Name)).Append('|').Append(pair.Value.UpdatedAt).Append('\n');
                    }

                    File.WriteAllText(_storePath, builder.ToString(), new UTF8Encoding(false));
                }
                catch (Exception e)
                {
                    Console.WriteLine("[警告] 写入 " + _storePath + " 失败: " + e.Message);
                }
            }
        }
    }
}
