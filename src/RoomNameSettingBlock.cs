using System;
using System.Collections.Generic;
using FairyGUI;
using GameLogic;
using RoomTitle.Modules.Overlay;
using Tools;
using UI;
using UnityEngine;

namespace RoomTitle.Modules.CustomRoom
{
    /// <summary>
    /// 「创建房间」面板（左侧设置栏）里的「房间名」输入块。
    ///
    /// 为什么在开房之前：房名要随游戏自己的 <c>CreateRoomC2S.Name</c> 发出去，
    /// 只有开房请求发出前定下来才带得走（等待面板里改的名字，服务端没有改名协议可用）。
    ///
    /// 位置：接在设置列表最后一行下面，左对齐、跟设置行同宽；
    /// 样式：照抄上面「密码：（不输入则为公开房间）」那一行 —— 一句说明文字 + 黑色圆角输入框。
    /// 行为：改动后右侧浮出「确定」按钮，点击才保存（限 <see cref="RoomNameStore.MaxLength"/> 字）；
    ///       留空保存 = 恢复默认房间名（开房时用房主昵称）。
    ///
    /// 挂载点是房间列表面板最外层（UIRoomListPanel），不是设置栏组件本身：
    /// 设置栏那个组件本身不够高，挂在它上面会被它的底边夹住，正是第一版「压在补全人机上」的原因。
    /// 坐标每次都换算成最外层坐标，面板有缩放/动画时也跟着走。
    /// </summary>
    internal static class RoomNameSettingBlock
    {
        internal const string BlockName = "OptiEngineRoomNameBlock";
        internal const string NoBotRowName = "OptiEngineFillBotsRow";

        private const string LabelMain = "房间名：";
        private const string LabelHint = "（不输入则为默认房间名）";
        private const string ButtonText = "确定";
        private static float LabelGap = 4f;
        private const float RowGap = 18f;
        private const float BoxRadius = 18f;
        private const float InputInset = 18f;

        private static UICom_RoomSetting _panel;
        private static GComponent _root;
        private static GComponent _block;
        private static GTextField _label;
        private static GTextField _labelHint;
        private static GTextInput _input;
        private static GGraph _boxBack;
        private static GComponent _button;
        private static GGraph _buttonBack;
        private static GTextField _buttonLabel;
        private static GTextField _labelShadow;
        private static GTextField _hintShadow;
        private static GTextField _buttonShadow;

        // 描边不再用 TextFormat.outline：那在 TMP 上是从白字往里吃（实测 0.45 时白字只剩 1 像素的芯、
        // 整行白像素从 8645 掉到 950），放大看就是「白字被黑边勒细了」，也就是用户说的「往里缩」。
        // 官方的观感是黑边从字形往外均匀撑开，所以这里改成：同一个字后面垫一层黑色同款文字，
        // 字号 = 白字 + 2×外扩量，黑色那层整体比白字大一圈 —— 往外扩、边缘平滑、没有 8 方向毛边。
        // 外扩量按实测比例定：官方「密码：」黑边 5px / 字高 45px ≈ 字号的 11%。
        private const float StrokeRatio = 0.11f;

        // 「确定」按钮照密码框那颗：粉色药丸 + 白字。粉色是从游戏截图里采的 (255,43,145)。
        private static readonly Color SureFill = new Color(1f, 0.169f, 0.569f, 1f);
        private static readonly Color SureText = Color.white;

        // 密码那一行的几何：房名行整段照抄它，差一点都不像。
        private static float _refLabelX = 16f;
        private static float _refBoxX = 16f;
        private static float _refBoxW = 600f;
        private static float _refBoxH = 64f;
        private static float _refBtnInset = 8f;
        private static float _refBtnW = 104f;
        private static float _refBtnH = 52f;
        private static bool _diagDumped;

        // 设置栏（UICom_RoomSetting）自己带着缩放：同样的「40 号字」在设置栏里和在我们挂的
        // 最外层（UIRoomWaitPanel）里画出来不一样大。所以几何和字号都要先换算成最外层单位，
        // 否则就是「字比别人小一半、按钮比别人大一圈」。
        private static float _refScale = 1f;
        private static float _refLabelXRoot = 16f;
        private static float _refBoxXRoot = 16f;
        private static float _refBoxWRoot = 600f;
        private static float _refBoxHRoot = 64f;
        private static float _refBtnWRoot = 104f;
        private static float _refBtnHRoot = 52f;
        private static float _refBtnInsetRoot = 8f;
        private static float _refBoxYRoot;
        private static float _refBtnTopRoot = 8f;
        private static float _refBtnScaleX = 1f;
        private static float _refBtnScaleY = 1f;

        private static CustomRoomNameController _owner;
        private static float _boxHeight = 56f;
        private static bool _labelShrunk;
        private static bool _logged;
        private static bool _btnLogged;
        /// <summary>true = 挂在「创建房间」面板上（还没有房间号，保存进「下次开房用的房名」）。</summary>
        private static bool _createMode;
        private static string _lastTyped;
        private static bool _prefilled;
        private static long _roomId;
        private static string _savedName = string.Empty;
        private static string _pendingLog;
        private static int _siblingCount;
        private static bool _clickLogged;

        // 设置行会随地图/规则变多（最多 7 行），多到一定程度就顶到「关闭房间」上：
        // 这一栏本身是固定高度的 GList（没有 ScrollPane，运行时也开不出来），
        // 所以溢出的部分直接移进一个自己裁剪的滚动视口里，滚轮/拖动都能滚。
        private static NativeSettings _native;
        private static OverlayScrollView _scroll;
        private static GComponent _panelHome;
        private static float _panelHomeX;
        private static float _panelHomeY;
        private static bool _wrapLogged;

        /// <summary>
        /// 创建时只对比草稿与审核结果，不自动保存。
        /// 返回 false 表示当前这块不是创建页（等待面板里的改名走自己的「确定」）。
        /// </summary>
        internal static bool TryGetCreateName(out string name)
        {
            name = string.Empty;
            try
            {
                if (!_createMode || _input == null) return false;
                name = RoomNameStore.Normalize(_input.text);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>把一条日志留给控制器统一打印（静态类不持有 logger）。</summary>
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

        /// <summary>每 0.1 秒由控制器调用：面板出现就挂上去，面板消失就放掉。</summary>
        internal static void Tick(CustomRoomNameController owner)
        {
            _owner = owner;
            if (_checking && Time.realtimeSinceStartup - _started >= 8f)
            {
                _checking = false;
                _ticket++;
                Tip("审核超时，房名未保存，请重试。");
            }

            UICom_RoomSetting panel;
            GComponent root;
            if (!Resolve(out panel, out root))
            {
                // 面板关了/换了页（比如创建面板退回列表）：必须真的从父节点上摘掉，
                // 否则这块会浮在房间列表上面。
                if (_block != null) Detach();
                else ClearRefs();
                return;
            }

            bool attached = false;
            try
            {
                attached = _block != null
                    && _block.parent != null
                    && ReferenceEquals(_root, root)
                    && ReferenceEquals(_panel, panel);
            }
            catch
            {
            }

            if (!attached)
            {
                Attach(panel, root);
                return;
            }

            SyncRoomName();
            Layout();

            // 视口在台上才轮询滚轮（面板关着时不滚）。
            if (_scroll != null) _scroll.Tick(true);
        }

        /// <summary>面板要没了：把挂上去的对象拆掉。</summary>
        internal static void Detach()
        {
            try
            {
                if (_block != null && _block.parent != null) _block.parent.RemoveChild(_block, true);
            }
            catch
            {
            }

            _native?.Dispose();
            _native = null;
            Unwrap();
            ClearRefs();
        }

        private static void ClearRefs()
        {
            _checking = false;
            _ticket++;
            _panel = null;
            _root = null;
            _block = null;
            _label = null;
            _labelHint = null;
            _input = null;
            _boxBack = null;
            _button = null;
            _buttonBack = null;
            _buttonLabel = null;
            _labelShadow = null;
            _hintShadow = null;
            _buttonShadow = null;
            _boxHeight = 56f;
            _labelShrunk = false;
            _diagDumped = false;
            _logged = false;
            _createMode = false;
            _prefilled = false;
            _lastTyped = null;
            _roomId = 0L;
            _savedName = string.Empty;
            _siblingCount = 0;
            _clickLogged = false;
            _wrapLogged = false;
            _scroll = null;
            _panelHome = null;
        }

        private static bool Resolve(out UICom_RoomSetting panel, out GComponent root)
        {
            panel = null;
            root = null;

            try
            {
                if (!SimpleSingletonProvider<UIManager>.hasInstance) return false;

                UIManager manager = SimpleSingletonProvider<UIManager>.inst;

                // 已经开着的房间：等待面板的设置栏是同一个 UICom_RoomSetting 组件，所以在这里
                // 改名走的是同一套保存逻辑；保存完立刻上传中转服务器，别人刷新列表就能看到新名字。
                RoomWaitPanel wait = manager.currentPanel as RoomWaitPanel;
                if (wait != null)
                {
                    UIRoomWaitPanel waitUi = wait.UIObject;
                    if (waitUi == null) return false;

                    UICom_RoomSetting waitSetting = waitUi.com_SetRoom as UICom_RoomSetting;
                    if (waitSetting == null) return false;

                    panel = waitSetting;
                    root = waitUi;
                    _createMode = false;
                    return true;
                }

                // 创建房间界面不是独立面板，它是房间列表面板里的一页（UIRoomListPanel.tab：0=列表，1=创建），
                // 打开方式是 RoomListPanel.OpenRoomCreate()：tab.selectedIndex = 1 再 CreateRoom_Refresh()。
                RoomListPanel list = SimpleSingletonProvider<UIManager>.inst.currentPanel as RoomListPanel;
                if (list == null) return false;

                UIRoomListPanel ui = list.UIObject;
                if (ui == null || ui.tab == null || ui.tab.selectedIndex != 1) return false;

                UICom_CreateRoom create = ui.com_CreateRoom as UICom_CreateRoom;
                if (create == null) return false;

                UICom_RoomSetting setting = create.com_RoomSetting;
                if (setting == null) return false;

                panel = setting;
                root = ui;
                _createMode = true;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void Attach(UICom_RoomSetting panel, GComponent root)
        {
            // Detach() 会 ClearRefs()，把 _createMode 一起复位；这里先留住，免得重新挂载后
            // 把创建面板当成房间等待面板、去读房间号。
            bool createMode = _createMode;
            Detach();
            _createMode = createMode;
            _panel = panel;
            _root = root;

            try
            {
                Build(panel, root);
                Note("创建房间面板已加上「房间名」输入框" + (_createMode ? "（开房前保存，随 CreateRoomC2S.Name 发出）" : ""));
            }
            catch (Exception e)
            {
                RoomLog.WarnOnce("房间名输入框创建失败", "房间名输入框创建失败: " + e.GetType().Name + " " + e.Message);
                Detach();
            }
        }

        private static void Build(UICom_RoomSetting panel, GComponent root)
        {
            _roomId = 0L;
            _savedName = string.Empty;
            _logged = false;

            GTextInput psw = null;
            try { psw = panel.txtField_PSW; }
            catch { }

            CaptureReference(panel, psw);

            float boxH = _refBoxHRoot > 0f ? _refBoxHRoot : (_refBoxH > 0f ? _refBoxH : 56f);
            _boxHeight = boxH;

            // 字号也要跟着换算：设置栏里的 40 号字，挂到最外层得乘上缩放系数才是同样大小。
            TextFormat baseFormat = ResolveLabelFormat(panel);
            TextFormat labelFormat = ScaleFormat(baseFormat, _refScale);
            TextFormat hintFormat = ScaleFormat(ResolveHintFormat(panel, baseFormat), _refScale);
            TextFormat inputFormat = psw != null && psw.textFormat != null
                ? ScaleFormat(psw.textFormat, _refScale)
                : labelFormat;

            if (!_diagDumped)
            {
                _diagDumped = true;
                Note("房名行字体诊断: " + DescribeFormat(labelFormat) + " / 括号提示: " + DescribeFormat(hintFormat));
                Note("密码行几何(设置栏单位): 标签x=" + _refLabelX.ToString("0") + " 框=(" + _refBoxX.ToString("0") + "," + _refBoxW.ToString("0") + "x" + _refBoxH.ToString("0")
                    + ") 按钮=" + _refBtnW.ToString("0") + "x" + _refBtnH.ToString("0") + " 右缩进" + _refBtnInset.ToString("0"));
                Note("密码行几何(最外层单位): 缩放x" + _refScale.ToString("0.000")
                    + " 框=" + _refBoxWRoot.ToString("0") + "x" + _refBoxHRoot.ToString("0")
                    + " 按钮=" + _refBtnWRoot.ToString("0") + "x" + _refBtnHRoot.ToString("0")
                    + " 右缩进" + _refBtnInsetRoot.ToString("0")
                    + " 标签x=" + _refLabelXRoot.ToString("0"));
                Note("面板文字控件: " + DumpFields(panel));
            }

            GComponent block = new GComponent();
            block.name = BlockName;
            block.opaque = false;
            // 注意：GComponent 的 touchable=false 会让整棵子树都收不到点击（HitTest 直接返回 null），
            // 所以这里必须是 true；空余区域靠 opaque=false 透传给下层。
            block.touchable = true;

            // ---- 照抄官方组件 ----
            // 把整个「房间设置栏」按包里的资源再造一份，从里面把游戏自己的整行文字和「确定」按钮直接取出来用。
            // 之前自己 new GTextField + 手填 TextFormat 一直翻车：TMP 的 outline 是字号的百分比，
            // 而且会被控件自己的边框裁掉，结果不是糊成黑块就是白字被勒细（1.5.4~1.5.8 全栽在这儿）。
            // 用游戏自己造出来的控件，这些换算就不用我们猜。
            GComponent official = CloneSettingPanel(panel);
            GTextField officialLabel = official != null ? FindField(official, "密") : null;
            GButton officialButton = null;
            UICom_RoomSetting officialSetting = official as UICom_RoomSetting;
            if (officialSetting != null)
            {
                Controller show = officialSetting.showPSWBtn;
                if (show != null) show.selectedIndex = 1;
                officialButton = officialSetting.btn_SurePSW;
            }

            if (officialLabel != null)
            {
                try { if (officialLabel.parent != null) officialLabel.parent.RemoveChild(officialLabel); }
                catch { }

                string originalText = officialLabel.text ?? string.Empty;
                officialLabel.name = BlockName + ".Label";
                officialLabel.touchable = false;
                officialLabel.visible = true;
                officialLabel.alpha = 1f;
                officialLabel.text = RewriteLine(originalText);
                block.AddChild(officialLabel);
                _label = officialLabel;
                _labelHint = null;
                Note("房名行文字: 直接用官方整行控件（「" + originalText.Replace("\n", " ") + "」→「"
                    + officialLabel.text.Replace("\n", " ") + "」，框 "
                    + officialLabel.width.ToString("0") + "x" + officialLabel.height.ToString("0") + "）");
            }
            else
            {
                _label = new GTextField();
                _label.name = BlockName + ".Label";
                _label.touchable = false;
                _label.singleLine = true;
                _label.autoSize = AutoSizeType.Both;
                _label.textFormat = CopyFormat(labelFormat, 0, Color.white, 0f);
                _label.text = LabelMain;
                block.AddChild(_label);

                _labelHint = new GTextField();
                _labelHint.name = BlockName + ".Hint";
                _labelHint.touchable = false;
                _labelHint.singleLine = true;
                _labelHint.autoSize = AutoSizeType.Both;
                _labelHint.textFormat = CopyFormat(hintFormat, 0, Color.white, 0f);
                _labelHint.text = LabelHint;
                block.AddChild(_labelHint);

                // 自建的文字没有官方那种边框留白，描边只能靠垫一层黑色副本往外扩。
                _labelShadow = CreateShadow(block, _label, BlockName + ".LabelShadow");
                _hintShadow = CreateShadow(block, _labelHint, BlockName + ".HintShadow");
            }

            // 纯黑圆角底自己画：游戏那个输入框的底色在运行时是半透明的，照抄会变成褐色。
            _boxBack = new GGraph();
            _boxBack.name = BlockName + ".Back";
            _boxBack.touchable = false;
            block.AddChild(_boxBack);

            _input = new GTextInput();
            _input.name = BlockName + ".Input";
            _input.singleLine = true;
            _input.maxLength = RoomNameStore.MaxLength;
            _input.textFormat = CopyFormat(inputFormat, 0, Color.white, CopyOutline(inputFormat));
            _input.touchable = true;
            _input.editable = true;
            _input.backgroundColor = new Color(0f, 0f, 0f, 0f);
            _input.corner = 0;
            _input.border = 0;
            _input.onChanged.Add((EventCallback0)RefreshButton);
            _input.onKeyDown.Add(OnInputKeyDown);
            _input.onClick.Add((EventCallback0)OnInputClicked);
            block.AddChild(_input);

            // 「确定」优先用官方那颗（从克隆出来的设置栏里取），样式和密码行完全一致。
            if (officialButton != null)
            {
                try { if (officialButton.parent != null) officialButton.parent.RemoveChild(officialButton); }
                catch { }

                ForceVisible(officialButton);
                officialButton.name = BlockName + ".Sure";
                officialButton.touchable = true;
                officialButton.visible = false;
                officialButton.onClick.Set((EventCallback0)OnClickSave);
                block.AddChild(officialButton);
                _button = officialButton;
                _buttonBack = null;
                _buttonLabel = null;
                Note("确定按钮: 直接用官方那颗（声明 " + officialButton.width.ToString("0") + "x"
                    + officialButton.height.ToString("0") + "）");
            }
            else
            {
                // 兜底：自己画一颗粉药丸 + 白字（样式仍按密码行那颗的实测比例）。
                _button = new GComponent();
                _button.opaque = false;

                _buttonBack = new GGraph();
                _buttonBack.name = BlockName + ".SureBack";
                _buttonBack.touchable = false;
                _button.AddChild(_buttonBack);

                _buttonLabel = new GTextField();
                _buttonLabel.name = BlockName + ".SureText";
                _buttonLabel.touchable = false;
                _buttonLabel.singleLine = true;
                _buttonLabel.autoSize = AutoSizeType.Both;
                _buttonLabel.textFormat = CopyFormat(labelFormat, 0, SureText, 0f);
                _buttonLabel.textFormat.bold = true;
                _buttonLabel.text = ButtonText;
                _button.AddChild(_buttonLabel);
                _buttonShadow = CreateShadow(_button, _buttonLabel, BlockName + ".SureShadow");

                _button.name = BlockName + ".Sure";
                _button.touchable = true;
                _button.visible = false;
                _button.onClick.Set((EventCallback0)OnClickSave);
                block.AddChild(_button);
                Note("确定按钮: 没取到官方那颗，改回自绘");
            }

            RemoveExisting(root);
            root.AddChild(block);
            _block = block;

            SyncRoomName();
            Layout(true);
            _native = NativeSettings.TryMount(panel.list_Setting, block, _refScale, Math.Min(_refLabelX, _refBoxX));
            if (_native == null) Layout();
            else Note("已挂载原生房间设置滚动列表");
            RefreshButton();
        }

        private static void RemoveExisting(GComponent root)
        {
            try
            {
                for (int i = root.numChildren - 1; i >= 0; i--)
                {
                    GObject child = root.GetChildAt(i);
                    if (child == null || child.name != BlockName) continue;
                    root.RemoveChild(child, true);
                }
            }
            catch
            {
            }
        }

        /// <summary>预填内容：创建面板用「上次保存的房名」，等待面板用「这个房间号上的房名」。</summary>
        private static void SyncRoomName()
        {
            if (_createMode)
            {
                if (_prefilled) return;
                _prefilled = true;

                _roomId = 0L;
                _savedName = _owner != null && _owner.Store != null ? _owner.Store.LatestName : string.Empty;
                if (_input != null) _input.text = _savedName;
                RefreshButton();

                if (!string.IsNullOrEmpty(_savedName))
                    Note("房名输入框已预填上次的房名「" + _savedName + "」，请先确认审核");
                return;
            }

            long id = CurrentRoomId();
            if (id == _roomId) return;

            _roomId = id;
            string name = _owner != null && _owner.Store != null ? _owner.Store.Get(id) : string.Empty;

            // 创建房间时写的名字只带「房间号未知」这一层记录；一进房间就把它挂到这个房间号上，
            // 这样房间列表（按房间号查）能看见，房间里改名也从它开始。
            if (string.IsNullOrEmpty(name) && id > 0L && _owner != null && _owner.Store != null)
            {
                string latest = _owner.Store.LatestName;
                if (!string.IsNullOrEmpty(latest) && RelayRooms.Allowed(latest) && IsOwner(id))
                {
                    _owner.Store.Save(id, latest);
                    name = latest;
                    Note("房间名: 把开房时写的「" + latest + "」挂到房间 " + id + " 上");
                    RelayRooms.Publish(id, latest);
                }
            }

            _savedName = name;
            if (_input != null) _input.text = name;
            RefreshButton();
        }

        private static void RefreshButton()
        {
            if (_button == null) return;

            string current = _input != null ? RoomNameStore.Normalize(_input.text) : string.Empty;

            // 未通过本次审核的历史房名也要显示确认按钮。
            if (_createMode)
            {
                string typed = _input != null ? RoomNameStore.Normalize(_input.text) : string.Empty;
                bool showCreate = typed != _savedName || !RelayRooms.Allowed(typed);
                if (_button.visible != showCreate) _button.visible = showCreate;

                if (typed != _lastTyped)
                {
                    _lastTyped = typed;
                    Note(typed.Length == 0
                        ? "房名输入框被清空: 开房时按房主昵称发"
                        : "房名输入框: 现在写的是「" + typed + "」，点「确定」后送审");
                }
                return;
            }

            // 等待面板：跟上面的密码框一样，改名之后才浮出「确定」，点了才保存。
            bool show = current != _savedName || !RelayRooms.Allowed(current);
            if (_button.visible != show) _button.visible = show;
            if (show && current != _lastTyped)
            {
                _lastTyped = current;
                Note("房间内改名: 现在写的是「" + current + "」，点「确定」保存并同步到服务器");
            }
            else if (!show)
            {
                _lastTyped = null;
            }
        }

        /// <summary>
        /// 面板后面还会往里加子件（玩家列表之类），加一次我们就被压到下面一次，点输入框就点不到。
        /// 所以同级数量一变就再提到最后。
        /// </summary>
        private static void RaiseToFront()
        {
            try
            {
                GComponent parent = _block != null ? _block.parent as GComponent : null;
                if (parent == null) return;
                if (parent.numChildren == _siblingCount) return;

                _siblingCount = parent.numChildren;
                parent.SetChildIndex(_block, parent.numChildren - 1);
            }
            catch
            {
            }
        }

        private static void OnInputClicked()
        {
            if (_clickLogged) return;
            _clickLogged = true;
            Note("房名输入框: 点到输入框了，打完按回车或点「确定」都算保存");
        }

        /// <summary>输入框里按回车等于点「确定」：按钮万一没画出来，这条路也能保存。</summary>
        private static void OnInputKeyDown(EventContext context)
        {
            try
            {
                if (context == null || context.inputEvent == null) return;
                KeyCode key = context.inputEvent.keyCode;
                if (key != KeyCode.Return && key != KeyCode.KeypadEnter) return;
                OnClickSave();
            }
            catch
            {
            }
        }

        private static int _ticket;
        private static float _started;
        private static bool _checking;

        internal static void Tip(string message)
        {
            try { SimpleSingletonProvider<UIManager>.inst.systemTips.ShowTips(message); }
            catch { RoomLog.WarnOnce(message, message); }
        }

        private static bool IsOwner(long id)
        {
            var game = SimpleSingletonProvider<GameLogicManager>.inst;
            var room = game?.room?.curRoomInfo;
            return room != null && room.Id == id && room.MasterId > 0 &&
                   game.account != null && game.account.GetPlayerID() == room.MasterId;
        }

        private static void OnClickSave()
        {
            if (_input == null || _owner?.Store == null) return;
            if (_checking) { Tip("正在审核房名，请稍候。"); return; }
            bool create = _createMode;
            long id = create ? 0 : CurrentRoomId();
            if (!create && (id <= 0 || !IsOwner(id))) { Tip("只有房主可以修改房名。"); return; }
            string name = RoomNameStore.Normalize(_input.text);
            int ticket = ++_ticket;
            _checking = true;
            _started = Time.realtimeSinceStartup;
            RelayRooms.CheckName(name, result =>
            {
                if (ticket != _ticket || !_checking) return;
                _checking = false;
                if (!Resolve(out var active, out var activeRoot) || active != _panel || activeRoot != _root) return;
                if (_input == null || _owner?.Store == null || create != _createMode ||
                    (!create && (id != CurrentRoomId() || !IsOwner(id))) ||
                    RoomNameStore.Normalize(_input.text) != name) return;
                if (Time.realtimeSinceStartup - _started >= 8f) result = "TIMEOUT";
                if (result != "OK")
                {
                    if (result != null && result.StartsWith("ERR SENSITIVE:", StringComparison.Ordinal))
                    {
                        string detail = result.Substring("ERR SENSITIVE:".Length).Trim();
                        Tip(detail.Length > 0 ? detail : "房名含敏感词，未保存，请修改后重试。");
                    }
                    else
                    {
                        Tip(result == "ERR SENSITIVE" ? "房名含敏感词，未保存，请修改后重试。" :
                            result == "ERR INVALID" ? "房名格式不符合要求，未保存。" :
                            result == "UNCONFIGURED" ? "请先配置并启用房名审核服务，房名未保存。" :
                            "审核服务暂不可用，房名未保存。");
                    }
                    return;
                }
                RelayRooms.Accept(name);
                if (!(create ? _owner.Store.SaveLatest(name) : _owner.Store.Save(id, name)))
                { Tip("房名保存失败，请重试。"); return; }
                _savedName = name;
                _input.text = name;
                RefreshButton();
                if (!create) _owner.OnNameSaved(id, name);
                Tip(name.Length == 0 ? "已恢复默认房名。" : "审核通过，房名已保存。");
            });
        }

        /// <summary>摆位置：宽度跟设置列表一致，接在最后一行（补全人机）下面，坐标换算到最外层。</summary>
        private static void Layout(bool measuring = false)
        {
            if (_panel == null || _root == null || _block == null || _block.parent == null) return;

            if (_native != null) { _native.Refresh(); return; }
            float panelX, panelY, width;
            ComputeAnchor(out panelX, out panelY, out width);

            // 横向整个照密码那一行来：标签从密码标签的 x 起，输入框用密码框的 x 和宽度。
            panelX = Math.Min(_refLabelX, _refBoxX);
            if (_refBoxWRoot > 1f) width = _refBoxWRoot;

            Vector2 local = ToRoot(panelX, panelY);
            float x = local.x;
            float y = local.y;

            float labelSize = _label != null && _label.textFormat != null && _label.textFormat.size > 0f
                ? _label.textFormat.size
                : 40f;
            float labelH = _label != null ? _label.height : 0f;
            if (_labelHint != null && _labelHint.height > labelH) labelH = _labelHint.height;
            float minLabelH = labelSize * 1.3f + 4f;
            if (labelH < minLabelH) labelH = minLabelH;

            float boxH = _boxHeight > 0f ? _boxHeight : 56f;
            float boxY = labelH + LabelGap;
            float totalH = boxY + boxH;

            // 设置行多到这一行会顶出设置栏底边时，把整栏（含这一行）挪进可裁剪的滚动视口：
            // 之后行位置照旧、滚动交给视口；没超就什么都不动（大多数房间只有 3~4 行设置）。
            float columnBottom = ColumnBottom();
            if (!measuring && _scroll == null && y + totalH > columnBottom - 4f && Wrap())
            {
                Layout();
                return;
            }

            if (_scroll != null)
            {
                // 视口里内容有多高就报多高，滚不滚由视口自己判断。
                _scroll.SetContentHeight(ContentHeight());
            }
            else
            {
                // 外面还有空间就往下放，实在到底了就整体上移（宁可贴着边，别压住别的东西）。
                float maxY = columnBottom - totalH - 8f;
                if (maxY > 0f && y > maxY) y = maxY;
                if (y < 0f) y = 0f;
            }

            if (Math.Abs(_block.x - x) > 0.5f || Math.Abs(_block.y - y) > 0.5f) _block.SetXY(x, y);

            // 标签/输入框的横向位置也换算到最外层单位（设置栏有缩放，直接减会错位）。
            float labelX = ToRoot(_refLabelX, 0f).x - x;
            float boxX = ToRoot(_refBoxX, 0f).x - x;

            // 大字「房间名：」+ 小字「（不输入则为默认房间名）」并排，整体太长就缩小字那段。
            float mainW = _label != null ? _label.width : 0f;
            float hintW = _labelHint != null ? _labelHint.width : 0f;
            if (!_labelShrunk && _labelHint != null && hintW > 1f && mainW + hintW + 4f > width)
            {
                TextFormat hintFormat = _labelHint.textFormat;
                if (hintFormat != null && hintFormat.size > 10)
                {
                    TextFormat shrunkHint = new TextFormat();
                    shrunkHint.CopyFrom(hintFormat);
                    int target = (int)(hintFormat.size * (width - mainW - 4f) / hintW);
                    if (target < hintFormat.size && target >= 10)
                    {
                        shrunkHint.size = target;
                        _labelHint.textFormat = shrunkHint;
                        hintW = _labelHint.width;
                        _labelShrunk = true;
                    }
                }
            }

            if (_label != null) _label.SetXY(labelX, 0f);
            if (_labelHint != null) _labelHint.SetXY(labelX + mainW + 2f, labelH - _labelHint.height);
            SyncShadow(_labelShadow, _label);
            SyncShadow(_hintShadow, _labelHint);

            if (_boxBack != null)
            {
                float radius = Math.Min(BoxRadius, boxH * 0.4f);
                _boxBack.DrawRoundRect(width, boxH, Color.black, new float[] { radius, radius, radius, radius });
                _boxBack.SetXY(boxX, boxY);
            }

            // 游戏那颗「确定」按截图像素实测：高 = 黑框高的 0.80 倍、宽 = 高的 1.83 倍、右边距 = 黑框高的 0.22 倍。
            // btn_SurePSW 声明的 164x102 是没算它自己缩放的「设计尺寸」，照抄会大 1.8 倍（屏幕上量到 218x135 对 128x70）。
            float btnH = Math.Max(20f, boxH * 0.80f);
            float btnW = Math.Max(40f, btnH * 1.83f);
            float btnInset = Math.Max(2f, boxH * 0.22f);
            bool btnShown = _button != null && _button.visible;

            if (_input != null)
            {
                float textH = _input.textFormat != null && _input.textFormat.size > 0 ? _input.textFormat.size * 1.15f : 30f;
                float inputW = width - InputInset - 6f - (btnShown ? btnW + 10f : 0f);
                _input.SetXY(boxX + InputInset, boxY + Math.Max(6f, (boxH - textH) * 0.5f - 1f));
                _input.SetSize(Math.Max(40f, inputW), Math.Max(20f, Math.Min(textH, boxH - 12f)));
            }

            if (_button != null)
            {
                if (_buttonBack != null)
                {
                    // 实测官方那颗「确定」：h=67 屏、顶行比满宽窄 21.5，单边内缩≈圆角半径 → r≈0.32h，不是胶囊。
                    float radius = btnH * 0.32f;
                    _buttonBack.DrawRoundRect(btnW, btnH, SureFill, new float[] { radius, radius, radius, radius });
                    _button.SetSize(btnW, btnH);
                    _button.SetScale(1f, 1f);
                    _button.SetXY(boxX + width - btnW - btnInset, boxY + (boxH - btnH) * 0.5f);
                }
                else
                {
                    // 官方那颗按钮的「声明尺寸」是 164x102，可它真正画出来的粉药丸只有里面一块，
                    // 所以不能拿声明尺寸去缩放（缩一半 = 药丸跟着缩小 + 内部偏移一起错位，上一版就是这么歪的）。
                    // 正确做法：保持 1:1，按密码行按钮相对密码框的实测偏移摆到我们这一行。
                    _button.SetScale(_refBtnScaleX, _refBtnScaleY);
                    float designW = _button.width > 1f ? _button.width : _refBtnWRoot / Math.Max(0.01f, _refBtnScaleX);
                    float naturalW = designW * _refBtnScaleX;
                    _button.SetXY(boxX + width - naturalW - _refBtnInsetRoot, boxY + _refBtnTopRoot);
                    _button.visible = btnShown;

                    if (!_btnLogged)
                    {
                        _btnLogged = true;
                        Note("确定按钮位置: 官方声明 " + designW.ToString("0") + "x" + _button.height.ToString("0")
                            + " 缩放 " + _refBtnScaleX.ToString("0.00") + "x" + _refBtnScaleY.ToString("0.00")
                            + "（实际 " + naturalW.ToString("0") + "x" + (_button.height * _refBtnScaleY).ToString("0") + "）"
                            + "，右缩进 " + _refBtnInsetRoot.ToString("0") + "，上偏移 " + _refBtnTopRoot.ToString("0")
                            + "；本行框 (" + boxX.ToString("0") + "," + boxY.ToString("0") + ") " + width.ToString("0") + "x" + boxH.ToString("0")
                            + "，落点 (" + _button.x.ToString("0") + "," + _button.y.ToString("0") + ")");
                    }
                }

                if (_buttonLabel != null)
                {
                    // 字跟着按钮高走：游戏那颗「确定」字高 40px / 按钮高 70px ≈ 0.57，字号约 0.68 倍按钮高。
                    int size = Math.Max(10, (int)Math.Round(btnH * 0.68f));
                    TextFormat sf = _buttonLabel.textFormat;
                    if (sf == null || sf.size != size)
                    {
                        _buttonLabel.textFormat = CopyFormat(sf, size, SureText, 0f);
                        _buttonLabel.textFormat.bold = true;
                    }

                    // 用 autoSize 让宽高跟着文字走，再自己居中 —— 这样垫字才能按「中心对齐」摆。
                    _buttonLabel.autoSize = AutoSizeType.Both;
                    _buttonLabel.align = AlignType.Left;
                    _buttonLabel.verticalAlign = VertAlignType.Top;
                    _buttonLabel.SetXY(
                        Math.Max(0f, (btnW - _buttonLabel.width) * 0.5f),
                        Math.Max(0f, (btnH - _buttonLabel.height) * 0.5f));
                    SyncShadow(_buttonShadow, _buttonLabel);
                }
            }

            _block.SetSize(boxX + width, totalH);
            RaiseToFront();

            if (!_logged)
            {
                _logged = true;
                Note("房间名行位置: 房间面板 " + _root.width.ToString("0") + "x" + _root.height.ToString("0")
                    + "，落到 (" + x.ToString("0") + "," + y.ToString("0") + ")"
                    + "，标签x " + labelX.ToString("0")
                    + "，框 (" + boxX.ToString("0") + ",宽 " + width.ToString("0") + ",高 " + boxH.ToString("0") + ")"
                    + "，标签高 " + labelH.ToString("0")
                    + "，确定按钮 " + btnW.ToString("0") + "x" + btnH.ToString("0")
                    + " 右边距 " + btnInset.ToString("0")
                    + "（黑框 x0.80/x1.83，游戏那颗实测 " + _refBtnWRoot.ToString("0") + "x" + _refBtnHRoot.ToString("0") + "）"
                    + (_buttonBack == null ? "（克隆）" : "（自绘）"));

                Note("房间名行坐标: 密码框 " + Global(_panel != null ? (GObject)_panel.txtField_PSW : null)
                    + " 密码行按钮 " + Global(_panel != null ? (GObject)_panel.btn_SurePSW : null)
                    + " | 本行标签 " + Global(_label)
                    + " 本行框 " + Global(_boxBack)
                    + " 行根 " + Global(_block));
            }
        }

        /// <summary>诊断用：控件左上角在屏幕上的绝对坐标。</summary>
        private static string Global(GObject obj)
        {
            if (obj == null) return "无";
            try
            {
                Vector2 p = obj.LocalToGlobal(Vector2.zero);
                return "(" + p.x.ToString("0") + "," + p.y.ToString("0") + ")";
            }
            catch { return "?"; }
        }

        /// <summary>挂载容器的直接父级：包了滚动视口时是视口内容层，否则是面板最外层。</summary>
        private static GComponent Host()
        {
            if (_scroll != null && _scroll.Content != null && !_scroll.Content.isDisposed) return _scroll.Content;
            return _root;
        }

        private static Vector2 ToRoot(float panelX, float panelY)
        {
            try
            {
                Vector2 global = _panel.LocalToGlobal(new Vector2(panelX, panelY));
                GComponent host = Host();
                Vector2 local = host != null ? host.GlobalToLocal(global) : global;
                return local;
            }
            catch
            {
                return new Vector2(panelX, panelY);
            }
        }

        /// <summary>设置栏自己的底边（最外层/视口内容单位）：内容超到这里才算「放不下」。</summary>
        private static float ColumnBottom()
        {
            float fallback = _root != null ? _root.height - 16f : 1000f;
            if (_panel == null) return fallback;
            try
            {
                float scale = _refScale > 0.01f ? _refScale : 1f;
                float bottom = ToRoot(0f, 0f).y + _panel.height * scale;
                return bottom > 40f ? bottom : fallback;
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>视口里内容的总高：设置栏所有子件的最低点，再并上我们这一行。</summary>
        private static float ContentHeight()
        {
            float scale = _refScale > 0.01f ? _refScale : 1f;
            float panelBottom = 0f;

            try
            {
                if (_panel != null)
                {
                    for (int i = 0; i < _panel.numChildren; i++)
                    {
                        GObject child = _panel.GetChildAt(i);
                        if (child == null || !child.visible) continue;
                        float sy = child.scaleY > 0.01f ? child.scaleY : 1f;
                        float bottom = child.y + child.height * sy;
                        if (bottom > panelBottom) panelBottom = bottom;
                    }
                }
            }
            catch
            {
            }

            float total = panelBottom * scale;
            if (_block != null && _block.y + _block.height > total) total = _block.y + _block.height;
            return total + 12f;
        }

        /// <summary>
        /// 把设置栏（连同我们这一行）挪进一个自己裁剪的滚动视口。
        /// 视口 = 设置栏自己的框，超出去的部分被裁掉，滚轮 / 按住拖都能滚 ——
        /// 游戏那个 list_Setting 是运行时 new 出来的 GList，没有 ScrollPane，
        /// 而 SetupOverflow / ScrollPane.set 都是 protected / private，外面开不出滚动，只能自己裁。
        /// </summary>
        private static bool Wrap()
        {
            if (_scroll != null || _panel == null || _root == null || _block == null) return false;

            try
            {
                Vector2 origin = ToRoot(0f, 0f);
                float scale = _refScale > 0.01f ? _refScale : 1f;
                float width = Mathf.Max(80f, _panel.width * scale);
                float height = Mathf.Max(80f, _panel.height * scale);

                _panelHome = _panel.parent;
                _panelHomeX = _panel.x;
                _panelHomeY = _panel.y;

                _scroll = new OverlayScrollView(_root, "OptiEngineRoomNameScroll");
                _scroll.SetMetrics(width, height);
                _scroll.Root.SetXY(origin.x, origin.y);

                if (_panel.parent != null) _panel.parent.RemoveChild(_panel, false);
                _scroll.Content.AddChild(_panel);
                _panel.SetXY(0f, 0f);

                if (_block.parent != null) _block.parent.RemoveChild(_block, false);
                _scroll.Content.AddChild(_block);

                if (!_wrapLogged)
                {
                    _wrapLogged = true;
                    Note("房名行: 设置行太多，这一栏改成滚动（可视 " + width.ToString("0") + "x" + height.ToString("0")
                        + "，内容 " + ContentHeight().ToString("0") + "，滚轮或按住拖都能滚）");
                }

                return true;
            }
            catch (Exception e)
            {
                Note("房名行: 开滚动视口失败 " + e.GetType().Name + " " + e.Message);
                _scroll = null;
                return false;
            }
        }

        /// <summary>拆掉滚动视口：先把设置栏搬回原来的父级和位置，再销毁视口（视口 Dispose 会连带销毁子件）。</summary>
        private static void Unwrap()
        {
            if (_scroll == null) return;

            try
            {
                if (_panel != null && !_panel.isDisposed && _scroll.Content != null && !_scroll.Content.isDisposed)
                {
                    if (_panel.parent == _scroll.Content) _scroll.Content.RemoveChild(_panel, false);
                    if (_panelHome != null && !_panelHome.isDisposed && _panel.parent != _panelHome) _panelHome.AddChild(_panel);
                    if (_panel.parent != null) _panel.SetXY(_panelHomeX, _panelHomeY);
                }
            }
            catch (Exception)
            {
            }

            try
            {
                if (_scroll.Root != null && !_scroll.Root.isDisposed) _scroll.Dispose();
            }
            catch (Exception)
            {
            }

            _scroll = null;
            _panelHome = null;
        }

        /// <summary>算出「设置列表最后一行下面」这一段在设置栏里的坐标。</summary>
        private static void ComputeAnchor(out float x, out float y, out float width)
        {
            x = 16f;
            width = 420f;
            y = 0f;

            GList list = null;
            try { list = _panel.list_Setting; }
            catch { }

            if (list != null)
            {
                // 设置行多到要滚动时，子项坐标不跟滚动走，得自己减掉滚动偏移。
                float scrollX = 0f;
                float scrollY = 0f;
                try
                {
                    if (list.scrollPane != null)
                    {
                        scrollX = list.scrollPane.posX;
                        scrollY = list.scrollPane.posY;
                    }
                }
                catch
                {
                }

                x = list.x - scrollX;
                if (list.width > 0f) width = list.width;
                y = list.y + list.height - scrollY;

                int count = list.numChildren;
                if (count > 0)
                {
                    GObject first = list.GetChildAt(0);
                    GObject last = list.GetChildAt(count - 1);
                    if (first != null)
                    {
                        x = list.x + first.x - scrollX;
                        if (first.width > 0f) width = first.width;
                    }
                    if (last != null) y = list.y + last.y + last.height - scrollY;
                }
            }
            else
            {
                try
                {
                    if (_panel.txt_RoomId != null) x = _panel.txt_RoomId.x;
                }
                catch
                {
                }
                y = _panel.height * 0.7f;
            }

            // 「补全人机」那一行也是挂在设置面板下面的，别压住它。
            float siblingBottom = RowBottom(NoBotRowName);
            if (siblingBottom > y) y = siblingBottom;

            y += RowGap;
        }

        private static float RowBottom(string childName)
        {
            float bottom = float.MinValue;
            try
            {
                for (int i = 0; i < _panel.numChildren; i++)
                {
                    GObject child = _panel.GetChildAt(i);
                    if (child == null || child.name != childName) continue;
                    float value = child.y + child.height;
                    if (value > bottom) bottom = value;
                }
            }
            catch
            {
            }

            return bottom == float.MinValue ? 0f : bottom;
        }

        private static long CurrentRoomId()
        {
            try
            {
                GameLogicManager gm = SimpleSingletonProvider<GameLogicManager>.inst;
                if (gm == null || gm.room == null || gm.room.curRoomInfo == null) return 0L;
                return gm.room.curRoomInfo.Id;
            }
            catch
            {
                return 0L;
            }
        }

        /// <summary>记下密码那一行的几何，房名行整段照抄：标签 x、输入框 x/宽/高、确定按钮尺寸与右缩进。
        /// 同时换算成最外层单位：设置栏（UICom_RoomSetting）自己带缩放，直接照抄数值会字小一半、按钮大一圈。</summary>
        private static void CaptureReference(UICom_RoomSetting panel, GTextInput psw)
        {
            if (psw != null)
            {
                if (psw.x > 0f) _refBoxX = psw.x;
                if (psw.width > 0f) _refBoxW = psw.width;
                if (psw.height > 0f) _refBoxH = psw.height;

                Vector2 boxMin = ToRoot(psw.x, psw.y);
                Vector2 boxMax = ToRoot(psw.x + psw.width, psw.y + psw.height);
                _refBoxXRoot = boxMin.x;
                _refBoxYRoot = boxMin.y;
                _refBoxWRoot = Math.Max(1f, boxMax.x - boxMin.x);
                _refBoxHRoot = Math.Max(1f, boxMax.y - boxMin.y);
                if (psw.height > 0f) _refScale = Math.Max(0.05f, _refBoxHRoot / psw.height);
            }

            GTextField label = FindField(panel, "密");
            if (label != null)
            {
                _refLabelX = label.x;
                _refLabelXRoot = ToRoot(label.x, label.y).x;
                if (psw != null && psw.y > label.y + 1f)
                {
                    float gap = psw.y - (label.y + label.height);
                    if (gap >= 0f && gap < 200f) LabelGap = gap * _refScale;
                }
            }

            GButton sure = null;
            try { sure = panel.btn_SurePSW; }
            catch { }

            if (sure != null)
            {
                if (sure.width > 0f) _refBtnW = sure.width;
                if (sure.height > 0f) _refBtnH = sure.height;
                if (psw != null && psw.width > 0f && sure.x > psw.x)
                {
                    float inset = psw.x + psw.width - (sure.x + sure.width);
                    if (inset >= 0f && inset < psw.width) _refBtnInset = inset;
                }

                // 游戏那颗按钮自己在控制器里带缩放（实测约 0.7），GObject.width 是「未缩放」的设计尺寸，
                // 所以外框必须按 scaleX/scaleY 算，否则会把 164x102 当成真实外框 → 按钮大 1.4 倍。
                float bx = sure.scaleX > 0.01f ? sure.scaleX : 1f;
                float by = sure.scaleY > 0.01f ? sure.scaleY : 1f;
                _refBtnScaleX = bx;
                _refBtnScaleY = by;

                Vector2 btnMin = ToRoot(sure.x, sure.y);
                Vector2 btnMax = ToRoot(sure.x + sure.width * bx, sure.y + sure.height * by);
                _refBtnWRoot = Math.Max(1f, btnMax.x - btnMin.x);
                _refBtnHRoot = Math.Max(1f, btnMax.y - btnMin.y);
                float insetRoot = (_refBoxXRoot + _refBoxWRoot) - btnMax.x;
                if (insetRoot >= 0f && insetRoot < _refBoxWRoot) _refBtnInsetRoot = insetRoot;
                float topRoot = btnMin.y - _refBoxYRoot;
                if (topRoot > -_refBoxHRoot && topRoot < _refBoxHRoot * 2f) _refBtnTopRoot = topRoot;
            }
        }

        /// <summary>
        /// 把整个「房间设置栏」按包里的资源再造一份，用来从里面取游戏自己做出来的文字控件和按钮。
        /// 只克隆、不挂到舞台上；取到需要的东西之后这份副本就丢掉。
        /// </summary>
        private static GComponent CloneSettingPanel(UICom_RoomSetting panel)
        {
            if (panel == null) return null;

            try
            {
                string url = panel.resourceURL;
                if (string.IsNullOrEmpty(url))
                {
                    Note("房名行文字: 设置栏没有 resourceURL，改回自建");
                    return null;
                }

                GComponent copy = UIPackage.CreateObjectFromURL(url) as GComponent;
                if (copy == null)
                {
                    Note("房名行文字: 设置栏克隆失败（" + url + "），改回自建");
                    return null;
                }

                copy.name = "OptiEngineRoomSettingCopy";
                Note("房名行文字: 已克隆整个设置栏（" + url + "，子件 " + copy.numChildren + " 个）");
                return copy;
            }
            catch (Exception e)
            {
                Note("房名行文字: 克隆设置栏异常 " + e.GetType().Name + " " + e.Message + "，改回自建");
                return null;
            }
        }

        /// <summary>把官方那行「密码：（不输入则为公开房间）」的文案换成房名的；UBB 标记（如 [size=29]）原样保留。</summary>
        private static string RewriteLine(string original)
        {
            string text = original ?? string.Empty;
            text = text.Replace("密码", "房间名");
            text = text.Replace("公开房间", "默认房间名");
            text = text.Replace("1-6位数字", "12字以内");
            return text;
        }

        /// <summary>把游戏里一段文字控件整件复制一份（字体/字号/描边/柔化都跟着 XML 走），只留空文字。</summary>
        private static GTextField CloneTextField(GTextField source)
        {
            if (source == null) return null;

            try
            {
                PackageItem item = source.packageItem;
                if (item == null)
                {
                    Note("房名行文字: 游戏那段文字没有 packageItem，改回自建");
                    return null;
                }

                GTextField clone = UIObjectFactory.NewObject(item) as GTextField;
                if (clone == null)
                {
                    Note("房名行文字: 克隆出来不是文字控件（" + source.GetType().Name + "），改回自建");
                    return null;
                }

                clone.text = string.Empty;
                return clone;
            }
            catch (Exception e)
            {
                Note("房名行文字: 克隆失败 " + e.GetType().Name + " " + e.Message + "，改回自建");
                return null;
            }
        }

        /// <summary>面板里第一段包含关键词的文字（跳过输入框自己的文字）。</summary>
        private static GTextField FindField(GComponent panel, string keyword)
        {
            try
            {
                for (int i = 0; i < panel.numChildren; i++)
                {
                    GTextField field = panel.GetChildAt(i) as GTextField;
                    if (field == null || field is GTextInput) continue;
                    string text = field.text;
                    if (string.IsNullOrEmpty(text)) continue;
                    if (text.IndexOf(keyword, StringComparison.Ordinal) < 0) continue;
                    return field;
                }
            }
            catch
            {
            }

            return null;
        }

        /// <summary>括号提示那段小字：优先用游戏里「（不输入则为公开房间）」那一小段的字号。</summary>
        private static TextFormat ResolveHintFormat(UICom_RoomSetting panel, TextFormat baseFormat)
        {
            TextFormat smaller = new TextFormat();
            if (baseFormat != null) smaller.CopyFrom(baseFormat);
            float size = baseFormat != null && baseFormat.size > 0f ? baseFormat.size : 40f;
            smaller.size = Math.Max(10, (int)Math.Round(size * 0.72f));

            // TextFormat.CopyFrom 不带 outline（实测复制完是 0.0），这里显式补上，小字才跟大字一样有黑边。
            if (baseFormat != null && baseFormat.outline > 0f)
            {
                smaller.outline = baseFormat.outline;
                smaller.outlineColor = baseFormat.outlineColor;
            }

            return smaller;
        }

        /// <summary>
        /// 输入框（GTextInput）走的是按像素描边的那条路，游戏自己填 2.0，照搬即可。
        /// </summary>
        private static float CopyOutline(TextFormat format)
        {
            if (format == null) return 0f;
            return format.outline > 0f ? format.outline : 0f;
        }

        /// <summary>
        /// 外扩描边用的垫字：同一段文字的黑色副本，字号比白字大 2×外扩量，插在白字下面一层。
        /// 用「整体放大一圈」而不是「8 个方向偏移」，边缘由字体自己光栅化，不会有阶梯毛边。
        /// </summary>
        private static GTextField CreateShadow(GComponent parent, GTextField main, string name)
        {
            if (parent == null || main == null || main.textFormat == null) return null;

            try
            {
                GTextField shadow = new GTextField();
                shadow.name = name;
                shadow.touchable = false;
                shadow.singleLine = main.singleLine;
                shadow.autoSize = AutoSizeType.Both;
                shadow.textFormat = CopyFormat(main.textFormat, 0, Color.black, 0f);
                shadow.text = main.text;
                parent.AddChild(shadow);

                // 先按索引插到白字下面，再把白字挪到最后一个子件上 —— 双保险，
                // 不依赖 SetChildIndex 搬动时谁上谁下（1.5.7 就是这里反了：黑字盖住了白字）。
                parent.SetChildIndex(shadow, parent.GetChildIndex(main));
                parent.RemoveChild(main);
                parent.AddChild(main);

                Note("房名行描边: 垫字已就位（" + name + "，白字在第 "
                    + parent.GetChildIndex(main) + "/" + (parent.numChildren - 1)
                    + " 层，黑字在第 " + parent.GetChildIndex(shadow) + " 层）");
                return shadow;
            }
            catch (Exception e)
            {
                Note("房名行描边: 垫字建失败 " + e.GetType().Name + " " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// 每帧把黑色垫字对齐到白字：文字与字号都和主字一模一样，只把整块按 StrokeRatio 等比放大。
        /// 之前用「字号大 2 倍外扩量 + 按量出来的宽高差居中」，一旦垫字自己的宽度还没算出来就会偏几像素，
        /// 字就糊成一团；同字号 + 缩放只依赖主字的宽高，永远对得上。
        /// </summary>
        private static void SyncShadow(GTextField shadow, GTextField main)
        {
            if (shadow == null || main == null || main.textFormat == null) return;

            try
            {
                if (!string.Equals(shadow.text, main.text)) shadow.text = main.text;

                TextFormat mf = main.textFormat;
                TextFormat sf = shadow.textFormat;
                if (sf == null || sf.size != mf.size || sf.color != Color.black)
                {
                    shadow.textFormat = CopyFormat(mf, mf.size, Color.black, 0f);
                }

                float scale = 1f + StrokeRatio * 2f;
                shadow.scaleX = scale;
                shadow.scaleY = scale;

                float w = main.width;
                float h = main.height;
                shadow.SetXY(
                    main.x - w * (scale - 1f) * 0.5f,
                    main.y - h * (scale - 1f) * 0.5f);
            }
            catch
            {
            }
        }

        /// <summary>克隆游戏自己那颗「确定」按钮（密码框右边那个），外观原样。</summary>
        private static GComponent ClonePasswordButton(UICom_RoomSetting panel)
        {
            try
            {
                GButton sure = panel.btn_SurePSW;
                if (sure == null) return null;

                PackageItem item = sure.packageItem;
                if (item == null) return null;

                GComponent clone = UIObjectFactory.NewObject(item) as GComponent;
                if (clone == null) return null;

                GButton button = clone as GButton;
                if (button != null) button.title = ButtonText;

                // 克隆件会把密码行控制器的「隐藏」页一起复制过来（控制器第 0 页就是把按钮藏起来），
                // 结果按钮有尺寸、能点，但一个像素都不画 —— 游戏里看到的就是「压根没有确定按钮」。
                // 所以这里把控制器拨到显示页，再把每个子件的 visible/alpha 强制打开。
                int shownChildren = ForceVisible(clone);
                Note("确定按钮: 克隆件子件 " + clone.numChildren + " 个，强制可见后 " + shownChildren + " 个");
                return clone;
            }
            catch (Exception e)
            {
                Note("确定按钮克隆失败: " + e.GetType().Name + " " + e.Message);
                return null;
            }
        }

        /// <summary>把克隆件的控制器拨到第 1 页（显示页），子件全部点亮，返回点亮的子件数。</summary>
        private static int ForceVisible(GComponent clone)
        {
            int count = 0;
            try
            {
                List<Controller> list = clone.Controllers;
                if (list != null)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        Controller c = list[i];
                        if (c != null && c.pageCount > 1) c.selectedIndex = 1;
                    }
                }
            }
            catch
            {
            }

            try
            {
                for (int i = 0; i < clone.numChildren; i++)
                {
                    GObject child = clone.GetChildAt(i);
                    if (child == null) continue;
                    child.visible = true;
                    child.alpha = 1f;
                    count++;
                }
                clone.visible = true;
                clone.alpha = 1f;
            }
            catch
            {
            }

            return count;
        }

        /// <summary>把面板上的文字控件列一遍，方便核对字号（只在前几次挂载时打）。</summary>
        private static string DumpFields(UICom_RoomSetting panel)
        {
            string result = string.Empty;
            try
            {
                int shown = 0;
                for (int i = 0; i < panel.numChildren && shown < 8; i++)
                {
                    GTextField field = panel.GetChildAt(i) as GTextField;
                    if (field == null) continue;
                    string text = field.text ?? string.Empty;
                    if (text.Length > 10) text = text.Substring(0, 10) + "…";
                    float size = field.textFormat != null ? field.textFormat.size : 0f;
                    float outline = field.textFormat != null ? field.textFormat.outline : 0f;
                    result += (shown == 0 ? string.Empty : "，")
                        + "#" + i + (field is GTextInput ? "(输入)" : string.Empty)
                        + "「" + text + "」" + size.ToString("0") + "/描" + outline.ToString("0.#");
                    shown++;
                }
            }
            catch
            {
            }

            return result.Length == 0 ? "（没找到文字控件）" : result;
        }

        /// <summary>尽量用游戏自己那一行说明文字（「密码：…」）的字体字号，找不到就用房间号那行。</summary>
        private static TextFormat ResolveLabelFormat(UICom_RoomSetting panel)
        {
            try
            {
                for (int i = 0; i < panel.numChildren; i++)
                {
                    GTextField field = panel.GetChildAt(i) as GTextField;
                    if (field == null || field is GTextInput) continue;

                    string text = field.text;
                    if (string.IsNullOrEmpty(text)) continue;
                    if (text.IndexOf("密", StringComparison.Ordinal) < 0) continue;
                    if (field.textFormat != null) return field.textFormat;
                }
            }
            catch
            {
            }

            try
            {
                if (panel.txt_RoomId != null && panel.txt_RoomId.textFormat != null) return panel.txt_RoomId.textFormat;
            }
            catch
            {
            }

            TextFormat fallback = new TextFormat();
            fallback.size = 22;
            fallback.color = Color.white;
            return fallback;
        }

        private static string DescribeFormat(TextFormat format)
        {
            if (format == null) return "null";
            Color c = format.color;
            return "字号=" + format.size.ToString("0")
                + " 色=(" + c.r.ToString("0.00") + "," + c.g.ToString("0.00") + "," + c.b.ToString("0.00") + "," + c.a.ToString("0.00") + ")"
                + " 描边=" + format.outline.ToString("0.0")
                + " 柔化=" + format.outlineSoftness.ToString("0.0")
                + " 粗体=" + format.bold
                + " 斜体=" + format.italic
                + " 字体=" + (string.IsNullOrEmpty(format.font) ? "(空)" : format.font)
                + " 阴影=(" + format.shadowOffset.x.ToString("0.0") + "," + format.shadowOffset.y.ToString("0.0") + ")";
        }

        /// <summary>把设置栏单位里的字号换算成最外层单位（设置栏那层带缩放）。</summary>
        private static TextFormat ScaleFormat(TextFormat source, float scale)
        {
            if (source == null) return null;

            TextFormat format = new TextFormat();
            format.CopyFrom(source);

            // CopyFrom 不复制描边（实测复制完 outline=0）。设置栏里「密码：」是 1.0，
            // 我们自己的 0.2 就是在这一步被抹成 0 的，所以必须显式补回来。
            format.outline = source.outline;
            format.outlineColor = source.outlineColor;
            format.outlineSoftness = source.outlineSoftness;
            format.faceDilate = source.faceDilate;

            if (format.size > 0 && scale > 0.01f && Math.Abs(scale - 1f) > 0.01f)
            {
                format.size = Math.Max(8, (int)Math.Round(format.size * scale));
            }

            return format;
        }

        private static TextFormat CopyFormat(TextFormat source, int size, Color color, float outline)
        {
            TextFormat format = new TextFormat();
            if (source != null) format.CopyFrom(source);

            if (string.IsNullOrEmpty(format.font))
            {
                try { format.font = UIConfig.defaultFont; }
                catch { }
            }

            if (size > 0) format.size = size;
            format.color = color;
            format.align = AlignType.Left;
            format.outline = outline;
            if (outline > 0f)
            {
                format.outlineColor = Color.black;
                // 柔化会把描边糊开、看起来反而变薄，官方那颗是硬边，这里也压成 0。
                format.outlineSoftness = 0f;
            }
            return format;
        }
    }
}
