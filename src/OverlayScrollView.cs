using System;
using System.Reflection;
using CesiumLoader.SDK.Logging;
using FairyGUI;
using UnityEngine;

namespace RoomTitle.Modules.Overlay
{
    /// <summary>
    /// 页面滚动视口。运行时 new 出来的 GComponent 没有 ScrollPane(它只在从 UI 包反序列化时创建),
    /// 所以这里自己裁剪 + 自己滚: 视口设 rootContainer.clipRect, 内容子容器整体上下移动。
    /// 滚轮和拖动都支持; 拖动超过阈值后吞掉子控件的点击, 免得手一滑把开关翻了。
    ///
    /// 滚轮有两条路: 一是订阅 rootContainer.onMouseWheel(FairyGUI 只把滚轮派发给当时的 touchTarget,
    /// 再冒泡上来), 二是每帧轮询 UnityEngine.Input.mouseScrollDelta 兜底 —— 实测前者不一定送到我们
    /// 这颗运行时拼出来的树上, 后者一定能拿到值。两条路用同一帧标记去重, 一帧只滚一次。
    /// </summary>
    internal sealed class OverlayScrollView : IDisposable
    {
        private const float StepDp = 64f;
        private const float SlopDp = 8f;
        private const float WheelSeconds = .14f;
        private const float DragResistance = .55f;

        /// <summary>UnityEngine.Input 在 InputLegacyModule 里, 本工程没有引用, 只能运行时反射拿。</summary>
        private static bool _wheelProbeDone;
        private static PropertyInfo _scrollDeltaProperty;

        private readonly GComponent _root;
        private readonly GComponent _content;
        private readonly OverlayMotion _motion = new OverlayMotion();
        private readonly string _name;
        private readonly ModLogger _log;

        private float _width;
        private float _height;
        private float _contentHeight;
        private float _offset;
        private float _step = StepDp;
        private float _slop = SlopDp;
        private float _dpr = 1f;
        private bool _disposed;

        private bool _pressed;
        private bool _dragging;
        private int _touchId = -1;
        private float _pressY;
        private float _pressOffset;

        /// <summary>处理过滚轮的那一帧; 两条输入路线共用, 避免一帧滚两次。</summary>
        private int _wheelFrame = -1;
        private bool _wheelLogged;
        private int _state = -1;
        private float _loggedContent = -1f;

        internal OverlayScrollView(GComponent parent, string name, ModLogger log = null)
        {
            _name = name;
            _log = log;

            _root = new GComponent { name = name, opaque = false, touchable = true };
            parent.AddChild(_root);

            _content = new GComponent { name = name + ".content", opaque = false, touchable = true };
            _root.AddChild(_content);

            // 这个游戏的 FairyGUI 是旧版: GObject 上没有 onMouseWheel, 只有 Container 上有。
            // ScrollPane 内部同样订阅 _owner.rootContainer.onMouseWheel。
            _root.rootContainer.onMouseWheel.Add(OnWheel);
            _root.onTouchBegin.Add(OnTouchBegin);
            _root.onTouchMove.Add(OnTouchMove);
            _root.onTouchEnd.Add(OnTouchEnd);
        }

        internal GComponent Root { get { return _root; } }

        /// <summary>页面根节点挂到这里, 位置仍是页面自己的 (0,0) 起算。</summary>
        internal GComponent Content { get { return _content; } }

        internal float Offset { get { return _offset; } }

        internal float MaxOffset
        {
            get { return Mathf.Max(0f, _contentHeight - _height); }
        }

        internal bool Scrollable { get { return MaxOffset > .5f; } }

        internal void SetMetrics(float width, float height)
        {
            _width = Mathf.Max(0f, width);
            _height = Mathf.Max(0f, height);
            _root.SetXY(0f, 0f);
            _root.SetSize(_width, _height);

            // 这才是真正生效的裁剪: GComponent.overflow 没有公开 setter, 运行时也没 ScrollPane。
            if (_width > 0f && _height > 0f)
                _root.rootContainer.clipRect = new Rect(0f, 0f, _width, _height);

            

            _content.SetSize(_width, Mathf.Max(_height, _contentHeight));
            ClampOffset();
            Apply();
            LogState();
        }

        /// <summary>页面报上来的内容总高(不含视口高度)。内容比视口矮时不滚, 但容器仍按视口高算。</summary>
        internal void SetContentHeight(float contentHeight)
        {
            float h = Mathf.Max(_height, contentHeight);
            if (Mathf.Abs(h - _contentHeight) < .5f) return;
            _contentHeight = h;
            _content.SetSize(_width, h);
            ClampOffset();
            Apply();
            LogState();
        }

        internal void ScrollToTop()
        {
            _motion.Clear();
            _offset = 0f;
            Apply();
        }

        /// <summary>每帧推进动画; 面板打开时才轮询滚轮(面板关着时这棵树还在舞台上, 不该继续滚)。</summary>
        internal void Tick(bool panelOpen)
        {
            _motion.Update(0f);
            if (panelOpen) PollWheel();
        }

        internal void PollWheel()
        {
            if (_disposed || _root == null || _root.isDisposed) return;
            if (!_root.visible || !_root.onStage) return;
            if (!Scrollable) return;
            if (_wheelFrame == Time.frameCount) return;

            float delta;
            if (!TryReadWheelDelta(out delta)) return;
            _wheelFrame = Time.frameCount;
            ScrollBy(delta, "轮询");
        }

        private void ClampOffset()
        {
            _offset = Mathf.Clamp(_offset, 0f, MaxOffset);
        }

        private void Apply()
        {
            if (_content == null || _content.isDisposed) return;
            // 取整到设备像素, 滚动时文字不会糊成半像素。
            float y = Mathf.Round(-_offset * _dpr) / _dpr;
            _content.SetXY(0f, y);
        }

        private void OnWheel(EventContext context)
        {
            if (!Scrollable || context == null || context.inputEvent == null) return;
            if (_wheelFrame == Time.frameCount) return;
            _wheelFrame = Time.frameCount;

            // 游戏原生 ScrollPane.__mouseWheel 是 offset += step * delta，与本类 ScrollBy 的减法相反；
            // 事件里拿到的正是原生同符号的值。优先用轮询读到的同一个量（符号已对齐），拿不到才把事件值取反。
            float delta;
            if (!TryReadWheelDelta(out delta))
                delta = -context.inputEvent.mouseWheelDelta / Mathf.Max(.5f, Stage.devicePixelRatio);
            ScrollBy(delta, "事件");
        }

        private void ScrollBy(float wheelDelta, string source)
        {
            if (!Scrollable) return;
            if (Mathf.Abs(wheelDelta) < .001f) return;

            _motion.Clear();
            float target = Mathf.Clamp(_offset - wheelDelta * _step, 0f, MaxOffset);
            if (Mathf.Abs(target - _offset) < .5f) return;

            if (!_wheelLogged && _log != null)
            {
                _wheelLogged = true;
                RoomLog.Info(_log, "滚动: " + _name + " 收到滚轮(" + source + ") delta=" + wheelDelta.ToString("0.###")
                    + " 视口=" + _height.ToString("0") + " 内容=" + _contentHeight.ToString("0")
                    + " 偏移=" + _offset.ToString("0") + "→" + target.ToString("0"));
            }

            _motion.To(_offset, target, WheelSeconds, OverlayEase.CubicOut, v =>
            {
                _offset = v;
                Apply();
            });
        }

        /// <summary>反射读 UnityEngine.Input.mouseScrollDelta.y(InputLegacyModule 没引用)。</summary>
        private static bool TryReadWheelDelta(out float delta)
        {
            delta = 0f;
            if (!_wheelProbeDone)
            {
                _wheelProbeDone = true;
                try
                {
                    Type input = Type.GetType("UnityEngine.Input, UnityEngine.InputLegacyModule");
                    if (input != null)
                        _scrollDeltaProperty = input.GetProperty("mouseScrollDelta", BindingFlags.Public | BindingFlags.Static);
                }
                catch (Exception)
                {
                    _scrollDeltaProperty = null;
                }
            }

            if (_scrollDeltaProperty == null) return false;
            try
            {
                object value = _scrollDeltaProperty.GetValue(null, null);
                if (!(value is Vector2)) return false;
                delta = ((Vector2)value).y;
                return Mathf.Abs(delta) > .001f;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>可滚状态或内容总高变了才打一行: 排查"滚轮没用"时先看这一行。</summary>
        [System.Diagnostics.Conditional("DEBUG")]
        private void LogState()
        {
            int now = Scrollable ? 1 : 0;
            bool heightChanged = Mathf.Abs(_contentHeight - _loggedContent) >= 4f;
            if (now == _state && !heightChanged) return;
            _state = now;
            _loggedContent = _contentHeight;
            if (_log == null) return;
            RoomLog.Info(_log, "滚动: " + _name + " 视口=" + _height.ToString("0")
                + " 内容=" + _contentHeight.ToString("0") + " 可滚=" + (now == 1));
        }

        private void OnTouchBegin(EventContext context)
        {
            if (!Scrollable || context == null || context.inputEvent == null) return;
            if (context.inputEvent.button != 0) return;

            _pressed = true;
            _dragging = false;
            _touchId = context.inputEvent.touchId;
            _pressY = _root.GlobalToLocal(context.inputEvent.position).y;
            _pressOffset = _offset;
            _motion.Clear();

            // 只登记触摸监视, 不抢子控件的点击; 真拖起来了再 CancelClick。
            context.CaptureTouch();
        }

        private void OnTouchMove(EventContext context)
        {
            if (!_pressed || context == null || context.inputEvent == null) return;
            float y = _root.GlobalToLocal(context.inputEvent.position).y;
            float dy = y - _pressY;
            if (!_dragging)
            {
                if (Mathf.Abs(dy) < _slop) return;
                _dragging = true;
                Stage.inst.CancelClick(_touchId);
            }

            float raw = _pressOffset - dy;
            float over = 0f;
            if (raw < 0f) over = raw;
            else if (raw > MaxOffset) over = raw - MaxOffset;
            _offset = Mathf.Clamp(raw - over * (1f - DragResistance), 0f, MaxOffset);
            Apply();
        }

        private void OnTouchEnd(EventContext context)
        {
            _pressed = false;
            _dragging = false;
            _touchId = -1;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _motion.Clear();
            try
            {
                _root.rootContainer.onMouseWheel.Remove(OnWheel);
                _root.onTouchBegin.Remove(OnTouchBegin);
                _root.onTouchMove.Remove(OnTouchMove);
                _root.onTouchEnd.Remove(OnTouchEnd);
            }
            catch (Exception) { }
            if (_content != null && !_content.isDisposed) _content.Dispose();
            if (_root != null && !_root.isDisposed) _root.Dispose();
        }
    }
}
