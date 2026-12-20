using System;
using System.Collections.Generic;
using FairyGUI;
using GameLogic;
using party.protocol;
using Tools;
using UI;
using UnityEngine;

namespace RoomTitle.Modules.CustomRoom
{
    /// <summary>
    /// 房间列表卡片上的「自定义房名」。
    ///
    /// 原版卡片把房间标签（长/疯狂/难度…）挂在 <c>list_RoomSetting</c> 里；
    /// 有自定义房名的房间就把这些标签清掉，在标签原来的位置写白字房名（卡面其它部分保持原样）。
    /// 房名来源三处：服务端下发的 <c>RoomShortInfo.Name</c>（带隐藏标记才算自定义）、本机配置记录、
    /// 中转服务器（<see cref="RelayRooms"/>，房主上传、别人拉取）。
    /// 不再有「随机挑一张卡片套个假名」的演示逻辑 —— 那只是通道没打通时的临时观感，会让人以为列表里真有个「演示房间」。
    /// </summary>
    internal static class RoomNameListDecorator
    {
        private const string TextName = "OptiEngineRoomNameText";

        private static CustomRoomNameController _owner;
        private static GList _list;
        private static ListItemRenderer _previous;
        private static readonly ListItemRenderer Wrapper = OnItemRendered;
        private static int _diagBudget;
        private static int _hookGeneration;
        private static readonly System.Collections.Generic.Dictionary<string, int> _videoStamp =
            new System.Collections.Generic.Dictionary<string, int>();

        /// <summary>每张卡片上次看到的视频名片地址，重进列表时用来把被清空的视频补回去。</summary>
        private static readonly System.Collections.Generic.Dictionary<string, string> _videoUrl =
            new System.Collections.Generic.Dictionary<string, string>();
        /// <summary>服务端下发的房间名快照（房间号 → 原始 Name），每个 Tick 重建一次。</summary>
        private static readonly Dictionary<long, string> _serverNames = new Dictionary<long, string>();
        private static string _pendingLog;


        private static int _videoLogBudget = 6;
        private static int _anchorLogBudget = 3;

        /// <summary>诊断日志的限额，别把日志刷满。</summary>
        [System.Diagnostics.Conditional("DEBUG")]
        private static void NoteVideo(string message)
        {
            if (_videoLogBudget <= 0) return;
            _videoLogBudget--;
            Note(message);
        }

        [System.Diagnostics.Conditional("DEBUG")]
        internal static void Note(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            _pendingLog = _pendingLog == null ? message : _pendingLog + " | " + message;
        }

        internal static string TakePendingLog()
        {
            string text = _pendingLog;
            _pendingLog = null;
            return text;
        }

        internal static void Tick(CustomRoomNameController owner)
        {
            _owner = owner;

            GList list = CurrentList();
            if (list == null)
            {
                _list = null;
                _previous = null;
                return;
            }

            bool hooked = false;
            try
            {
                hooked = ReferenceEquals(list, _list) && ReferenceEquals(list.itemRenderer, Wrapper);
            }
            catch
            {
            }

            RefreshServerNames();

            if (!hooked) Hook(list);
            else RepickIfNeeded(list);
        }

        /// <summary>
        /// 抓一份「房间号 → 服务端房名」的快照。房间名是服务端字段（<c>RoomShortInfo.Name</c>），
        /// 房主装了模组就会带隐藏标记，剥掉标记就是自定义房名 —— 这样别人也能看到。
        /// </summary>
        private static void RefreshServerNames()
        {
            if (_owner == null) return;

            _serverNames.Clear();

            List<RoomShortInfo> infos = null;
            try
            {
                GameLogicManager gm = SimpleSingletonProvider<GameLogicManager>.inst;
                RoomListLogic list = gm != null ? gm.roomList : null;
                if (list != null) infos = list.GetRoomLabelInfos();
            }
            catch
            {
            }

            if (infos == null) return;

            for (int i = 0; i < infos.Count; i++)
            {
                RoomShortInfo info = infos[i];
                if (info == null) continue;
                _serverNames[info.Id] = info.Name ?? string.Empty;

                // 顺手记下「这个房间对应哪个 Steam 大厅」，房名要从大厅里读回来。
                SteamLobbyNames.NoteRoom(info.Id, info.SteamLobbyId);

                // 同时问一下中转服务器：这一页里有没有别人上传过房名。
                RelayRooms.RequestQuery(info.Id);
            }
        }

        /// <summary>服务端房名剥掉标记后得到自定义房名；不是自定义房间返回 null。</summary>
        private static string CustomNameFromServer(long roomId)
        {
            string raw;
            if (!_serverNames.TryGetValue(roomId, out raw)) return null;
            return RoomNameRelay.Unmark(raw);
        }

        internal static void Detach()
        {
            try
            {
                if (_list != null && ReferenceEquals(_list.itemRenderer, Wrapper)) _list.itemRenderer = _previous;
            }
            catch
            {
            }

            _list = null;
            _previous = null;
        }

        private static void Hook(GList list)
        {
            try
            {
                if (!ReferenceEquals(list.itemRenderer, Wrapper)) _previous = list.itemRenderer;
                list.itemRenderer = Wrapper;
                _list = list;
                _diagBudget = 8;
                _hookGeneration++;
                _videoStamp.Clear();
                _videoLogBudget = 8;
                Note("房间列表: 已接上房名渲染");
                RepickIfNeeded(list);
            }
            catch (Exception e)
            {
                RoomLog.WarnOnce("房间列表接管失败", "房间列表接管失败: " + e.GetType().Name + " " + e.Message);
            }
        }

        /// <summary>已挂上的卡片逐个校准（卡片会池化复用，房间换了要还原上一张的样子）。</summary>
        private static void RepickIfNeeded(GList list)
        {
            int count = 0;
            try { count = list.numItems; }
            catch { }

            try
            {
                for (int i = 0; i < count; i++)
                {
                    GObject item = list.GetChildAt(i);
                    if (item == null) continue;
                    Apply(i, item);
                }
            }
            catch
            {
            }
        }

        private static void OnItemRendered(int index, GObject item)
        {
            // 视频名片要在游戏渲染之前修，它渲染完就不管了。
            try { RepairVideoLabel(item); }
            catch { }

            if (_previous != null)
            {
                try { _previous(index, item); }
                catch (Exception e) { RoomLog.WarnOnce("原卡片渲染异常", "原卡片渲染异常: " + e.GetType().Name + " " + e.Message); }
            }

            // 游戏渲染完若视频名片仍为空（它只在 URL 变化时重播），替它补一次。
            try { EnsureVideo(item); }
            catch (Exception e) { NoteVideo("动态名片补播异常: " + e.GetType().Name + " " + e.Message); }

            try { Apply(index, item); }
            catch (Exception e) { RoomLog.WarnOnce("房名写卡片异常", "房名写卡片异常: " + e.GetType().Name + " " + e.Message); }

            try { Diagnose(index, item); }
            catch { }
        }

        /// <summary>
        /// 动态名片是 CriMana 视频：游戏只在 URL 变化时才重播（见 RoomListPanel.RefreshMasterLabel），
        /// 而列表卡片是池化复用的，重进列表时 loader_Video.data 还是上次那个 URL，守卫一跳过就再也没视频 —— 名片空白。
        /// 这里在游戏渲染前把它记的 URL 抹掉，逼它重播一次；每进一次列表对每张卡只做一次，免得每次刷新都重启视频。
        /// </summary>
        private static void RepairVideoLabel(GObject item)
        {
            UIRoomList_Item_Button card = item as UIRoomList_Item_Button;
            if (card == null) return;

            string key = card.id ?? string.Empty;
            int stamp;
            if (_videoStamp.TryGetValue(key, out stamp) && stamp == _hookGeneration) return;

            UIRoomList_PlayerLabel_Loader label = null;
            try { label = card.com_PlayerLabel; }
            catch { }

            if (label == null)
            {
                NoteVideo("动态名片诊断: 卡片 " + card.id + " 没有 com_PlayerLabel");
                return;
            }

            if (label.loader_Video == null)
            {
                NoteVideo("动态名片诊断: 卡片 " + card.id + " 没有 loader_Video");
                return;
            }

            if (_videoStamp.Count > 96) _videoStamp.Clear();
            _videoStamp[key] = _hookGeneration;

            try
            {
                object data = label.loader_Video.data;
                NoteVideo("动态名片诊断: 卡片 " + card.id
                    + " 类型=" + (label.type != null ? label.type.selectedIndex.ToString() : "?")
                    + " 视频地址=" + (data == null ? "(空)" : data.GetType().Name + ":" + data)
                    + " 图片=" + (label.loader_Image != null && !string.IsNullOrEmpty(label.loader_Image.url) ? "有" : "空"));

                if (data is string)
                {
                    label.loader_Video.data = null;
                    Note("动态名片: 清掉上次的视频地址，让游戏重播（卡片 " + card.id + "）");
                }
            }
            catch (Exception e)
            {
                Note("动态名片修复异常: " + e.GetType().Name + " " + e.Message);
            }
        }

        /// <summary>
        /// 游戏渲染完成后兜底：这张卡是视频名片（型 1）但视频地址被清空了、视频没在放，
        /// 就用上次记下的地址重新播一次。CriMana 的控制器是挂在 GGraph 自己的 GameObject 上的，
        /// 卡片被回收后控制器随之销毁，所以必须重播而不是等它自己恢复。
        /// </summary>
        private static void EnsureVideo(GObject item)
        {
            UIRoomList_Item_Button card = item as UIRoomList_Item_Button;
            if (card == null) return;

            UIRoomList_PlayerLabel_Loader label;
            try { label = card.com_PlayerLabel; }
            catch { return; }
            if (label == null || label.loader_Video == null) return;

            int type = label.type != null ? label.type.selectedIndex : 0;
            long roomId = RoomId(card);
            string key = roomId.ToString();

            // 渲染完之后 card.data 才是这张卡当前显示的房间号，用它当键才不会把别人的视频播到这张卡上。
            object current = label.loader_Video.data;
            if (current is string currentUrl && !string.IsNullOrEmpty(currentUrl))
            {
                if (roomId > 0 && _videoUrl.Count < 256) _videoUrl[key] = currentUrl;
                return;
            }

            if (type != 1 || roomId <= 0) return;

            string url;
            if (!_videoUrl.TryGetValue(key, out url) || string.IsNullOrEmpty(url)) return;

            label.loader_Video.data = url;
            NoteVideo("动态名片: 补播视频（卡片 " + card.id + " 地址 " + url + "）");
            InvokePlay(url, label.loader_Video);
        }

        /// <summary>
        /// 用反射调 CriMovieManager.Play：它的返回值是 UniTask&lt;Player&gt;，而 Player 在
        /// CriMw.CriWare.Runtime 里，游戏作 IL2CPP 发行根本没带这个程序集，直接调用编译不过。
        /// 反射调用与游戏自己的调用完全一样（同一份实现），只是返回的 UniTask 只能拿到 object。
        /// </summary>
        private static void InvokePlay(string url, GGraph graph)
        {
            try
            {
                System.Reflection.MethodInfo play = ResolvePlayMethod();
                if (play == null) { NoteVideo("动态名片: 找不到 CriMovieManager.Play，补播跳过"); return; }
                System.Reflection.ParameterInfo[] ps = play.GetParameters();
                object[] args = new object[ps.Length];
                args[0] = url;
                args[1] = graph;
                for (int i = 2; i < args.Length; i++) args[i] = System.Reflection.Missing.Value;
                object result = play.Invoke(CriMovieManager.inst, args);
                if (result != null)
                {
                    System.Reflection.MethodInfo forget = result.GetType().GetMethod("Forget", Type.EmptyTypes);
                    if (forget != null) forget.Invoke(result, null);
                }
            }
            catch (Exception e)
            {
                Note("动态名片补播失败: " + (e.InnerException != null ? e.InnerException.GetType().Name + " " + e.InnerException.Message : e.GetType().Name + " " + e.Message));
            }
        }

        private static System.Reflection.MethodInfo _playMethod;
        private static bool _playMethodResolved;

        private static System.Reflection.MethodInfo ResolvePlayMethod()
        {
            if (_playMethodResolved) return _playMethod;
            _playMethodResolved = true;
            try
            {
                foreach (System.Reflection.MethodInfo m in typeof(CriMovieManager).GetMethods(
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                {
                    if (m.Name != "Play") continue;
                    System.Reflection.ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length >= 2 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == typeof(GGraph))
                    {
                        _playMethod = m;
                        break;
                    }
                }
            }
            catch { }
            return _playMethod;
        }

        /// <summary>临时诊断：每次列表打开的头几张卡片，记录游戏渲染完那一刻的标签数量。</summary>
        private static void Diagnose(int index, GObject item)
        {
            if (_diagBudget <= 0) return;

            UIRoomList_Item_Button card = item as UIRoomList_Item_Button;
            if (card == null) return;

            _diagBudget--;

            int items = -1;
            int children = -1;
            try
            {
                GList tags = card.list_RoomSetting;
                if (tags != null)
                {
                    items = tags.numItems;
                    children = tags.numChildren;
                }
            }
            catch
            {
            }

            string label = "?";
            try
            {
                UIRoomList_PlayerLabel_Loader pl = card.com_PlayerLabel;
                if (pl == null) label = "无";
                else
                {
                    object data = pl.loader_Video != null ? pl.loader_Video.data : null;
                    label = "型" + (pl.type != null ? pl.type.selectedIndex.ToString() : "?")
                        + "/视频" + (data == null ? "空" : data.GetType().Name + ":" + data)
                        + "/图" + (pl.loader_Image != null && !string.IsNullOrEmpty(pl.loader_Image.url) ? "有" : "空");
                }
            }
            catch (Exception e) { label = e.GetType().Name; }

            Note("卡片诊断 " + (index + 1) + ": 房间号=" + RoomId(card) + " 标签项=" + items + " 标签子件=" + children + " 名片=" + label);
        }

        private static void Apply(int index, GObject item)
        {
            UIRoomList_Item_Button card = item as UIRoomList_Item_Button;
            if (card == null) return;

            RoomNameStore store = _owner != null ? _owner.Store : null;
            if (store == null) return;

            long roomId = RoomId(card);

            // 服务器返回的空槽位（房间号 0）是没数据的占位卡片，会显示成破图头像 + 空白药丸，
            // 直接藏掉；等它被复用成真实房间（有房间号）再放回来。
            if (roomId <= 0)
            {
                if (card.visible) card.visible = false;
                return;
            }

            if (!card.visible) card.visible = true;

            // 优先用服务端下发的房名（别人开的房间也能看到）；服务端没有再用本机记录。
            string name = CustomNameFromServer(roomId);
            if (string.IsNullOrEmpty(name)) name = store.Get(roomId);

            // 再问中转服务器：房主装了本模组就会把房名传上去，别人也能看到。
            if (string.IsNullOrEmpty(name)) name = RelayRooms.Peek(roomId);

            // 再不行就问 Steam 大厅：房主装了本模组的话，房名写在他自己开的大厅数据里。
            if (string.IsNullOrEmpty(name))
            {
                ulong lobbyId = SteamLobbyNames.LobbyOf(roomId);
                if (lobbyId != 0) name = SteamLobbyNames.Peek(lobbyId);
            }

            // 先把这张卡片上我们改过的东西全部还原，再决定这一帧要不要覆盖。
            // 卡片是池化复用的，房间在列表里会轮换，靠「下一次渲染时复原」才不会留下空白。
            RestoreTags(card);

            if (string.IsNullOrEmpty(name))
            {
                RemoveNameText(card);
                return;
            }

            HideTags(card);
            WriteNameText(card, name);
        }

        /// <summary>
        /// 把游戏画好的标签藏起来（不销毁）。销毁之后游戏不会重画那一格，
        /// 演示卡片一换房间，原来那张就永远空着 —— 藏起来才能可靠复原。
        /// </summary>
        private static void HideTags(UIRoomList_Item_Button card)
        {
            GList tags = null;
            try { tags = card.list_RoomSetting; }
            catch { }

            if (tags == null) return;

            for (int i = 0; i < tags.numChildren; i++)
            {
                GObject child = tags.GetChildAt(i);
                if (child != null && child.visible) child.visible = false;
            }
        }

        /// <summary>把藏起来的标签放回去；游戏自己新画的标签本来可见，不受影响。</summary>
        private static void RestoreTags(UIRoomList_Item_Button card)
        {
            GList tags = null;
            try { tags = card.list_RoomSetting; }
            catch { }

            if (tags == null) return;

            for (int i = 0; i < tags.numChildren; i++)
            {
                GObject child = tags.GetChildAt(i);
                if (child != null && !child.visible) child.visible = true;
            }
        }

        private static void WriteNameText(UIRoomList_Item_Button card, string name)
        {
            GList tags = null;
            try { tags = card.list_RoomSetting; }
            catch { }

            float x = 16f;
            float y = 8f;
            float width = card.width - 32f;
            float height = 24f;

            GObject firstTag = null;
            float tagsY = -1f;
            if (tags != null)
            {
                x = tags.x;
                y = tags.y;
                tagsY = tags.y;
                if (tags.width > 0f) width = Math.Min(tags.width, card.width - x - 8f);
                if (tags.height > 0f) height = tags.height;
                try { if (tags.numChildren > 0) firstTag = tags.GetChildAt(0); }
                catch { }
                if (firstTag != null && firstTag.height > 4f) height = firstTag.height;
            }

            // 房名原来是贴着卡片底边（标签列表本身就在下半部），往上收到地图名药丸正下方，
            // 也就是原来标签那一行的位置；标签行在上面时仍以标签行为准，两者取更靠上的那个。
            float anchorY = tagsY >= 0f ? tagsY : y;
            if (firstTag != null) anchorY = tagsY + firstTag.y;
            try
            {
                GTextField mapName = card.txt_MapName;
                if (mapName != null && mapName.height > 0f)
                {
                    float underPill = mapName.y + mapName.height + 6f;
                    if (underPill < anchorY) anchorY = underPill;
                }
            }
            catch { }
            if (anchorY < 4f) anchorY = 4f;
            if (card.height > 8f && anchorY + height > card.height - 4f) anchorY = Math.Max(4f, card.height - 4f - height);
            y = anchorY;

            if (width <= 8f) width = Math.Max(8f, card.width - x - 8f);
            if (height <= 4f) height = 24f;

            if (_anchorLogBudget > 0)
            {
                _anchorLogBudget--;
                string mapInfo = "?";
                try
                {
                    GTextField mapName = card.txt_MapName;
                    if (mapName != null) mapInfo = mapName.y.ToString("0") + " h" + mapName.height.ToString("0");
                }
                catch { }
                Note("卡面房名位置: 卡片 h=" + card.height.ToString("0") + " 地图名 y=" + mapInfo
                    + " 标签行 y=" + tagsY.ToString("0") + " 首标签 y=" + (firstTag != null ? firstTag.y.ToString("0") : "-")
                    + " 落点 y=" + y.ToString("0") + " 高 " + height.ToString("0"));
            }

            GTextField existing = card.GetChild(TextName) as GTextField;
            if (existing != null)
            {
                existing.text = name;
                existing.SetXY(x, y);
                existing.SetSize(width, height);
                return;
            }

            GTextField source = null;
            try { source = card.txt_MapName; }
            catch { }

            TextFormat format = new TextFormat();
            if (source != null && source.textFormat != null) format.CopyFrom(source.textFormat);
            if (string.IsNullOrEmpty(format.font))
            {
                try { format.font = UIConfig.defaultFont; }
                catch { }
            }

            // 卡面是白底：沿用地图名那行的深色字，别强制白色（白底白字等于没写）。
            format.color = ReadableColor(source != null && source.textFormat != null ? source.textFormat.color : Color.black);
            format.align = AlignType.Left;
            format.bold = false;
            if (format.size <= 0) format.size = 20;

            GTextField text = new GTextField();
            text.name = TextName;
            text.touchable = false;
            text.singleLine = true;
            text.autoSize = AutoSizeType.None;
            text.verticalAlign = VertAlignType.Middle;
            text.textFormat = format;
            // 不要沿用地图名的描边：这版 FairyGUI 的 outline 会被放大成实心黑块
            text.stroke = 0f;
            text.text = name;
            text.SetXY(x, y);
            text.SetSize(width, height);
            card.AddChild(text);
        }

        /// <summary>亮度太高（白字）就换成深色，白底卡片上才看得见。</summary>
        private static Color ReadableColor(Color color)
        {
            float lum = 0.299f * color.r + 0.587f * color.g + 0.114f * color.b;
            if (lum > 0.75f) return new Color(0.16f, 0.13f, 0.22f, 1f);
            return color;
        }

        private static void RemoveNameText(UIRoomList_Item_Button card)
        {
            try
            {
                GObject existing = card.GetChild(TextName);
                if (existing == null) return;
                existing.RemoveFromParent();
                existing.Dispose();
            }
            catch
            {
            }
        }

        private static long RoomId(UIRoomList_Item_Button card)
        {
            object data = null;
            try { data = card.data; }
            catch { }

            if (data == null) return 0L;
            try { return Convert.ToInt64(data); }
            catch { return 0L; }
        }

        private static GList CurrentList()
        {
            try
            {
                if (!SimpleSingletonProvider<UIManager>.hasInstance) return null;

                RoomListPanel panel = SimpleSingletonProvider<UIManager>.inst.currentPanel as RoomListPanel;
                if (panel == null) return null;

                UIRoomListPanel ui = panel.UIObject;
                if (ui == null) return null;

                return ui.list_Room;
            }
            catch
            {
                return null;
            }
        }
    }
}
