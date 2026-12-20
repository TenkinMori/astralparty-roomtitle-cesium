// 手写的补间驱动。刻意不用 FairyGUI 的 GTween: 根组件会因主题/选项变化整体销毁重建
// (GTween 会留悬空目标), 而且 GTween 跟着 Time.timeScale 走, 变速模组一改倍速动画就变味。
using System;
using System.Collections.Generic;
using UnityEngine;

namespace RoomTitle.Modules.Overlay
{
    internal enum OverlayEase
    {
        Linear,
        SineInOut,
        CubicOut,
        CubicIn,
        QuartOut,
    }

    internal static class OverlayEasing
    {
        internal static float Apply(OverlayEase ease, float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            switch (ease)
            {
                case OverlayEase.SineInOut:
                    return -(Mathf.Cos(Mathf.PI * t) - 1f) * .5f;
                case OverlayEase.CubicOut:
                {
                    float q = 1f - t;
                    return 1f - q * q * q;
                }
                case OverlayEase.CubicIn:
                    return t * t * t;
                case OverlayEase.QuartOut:
                {
                    float q = 1f - t;
                    return 1f - q * q * q * q;
                }
                default:
                    return t;
            }
        }
    }

    /// <summary>按真实时间的帧驱动插值器。</summary>
    internal sealed class OverlayMotion
    {
        private sealed class Entry
        {
            internal float From;
            internal float To;
            internal float Duration;
            internal float DelayRemaining;
            internal float Elapsed;
            internal OverlayEase Ease;
            internal Action<float> Apply;
            internal Action Done;
        }

        private readonly List<Entry> _entries = new List<Entry>();

        internal void Clear() { _entries.Clear(); }

        /// <summary>没有任何动画在跑, 即布局已停在最终值。</summary>
        internal bool Idle => _entries.Count == 0;

        internal void To(float from, float to, float duration, OverlayEase ease, Action<float> apply,
            float delay = 0f, Action done = null)
        {
            apply(from);
            if (duration <= 0f)
            {
                if (delay > 0f)
                {
                    _entries.Add(new Entry { From = from, To = to, Duration = 0f, DelayRemaining = delay, Ease = ease, Apply = apply, Done = done });
                    return;
                }
                apply(to);
                done?.Invoke();
                return;
            }
            _entries.Add(new Entry
            {
                From = from, To = to, Duration = duration, DelayRemaining = Mathf.Max(0f, delay),
                Ease = ease, Apply = apply, Done = done,
            });
        }

        internal void Update(float now)
        {
            if (_entries.Count == 0) return;
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                var entry = _entries[i];
                if (entry.DelayRemaining > 0f)
                {
                    entry.DelayRemaining -= Time.unscaledDeltaTime;
                    continue;
                }
                entry.Elapsed += Time.unscaledDeltaTime;
                float t = Mathf.Clamp01(entry.Elapsed / entry.Duration);
                if (t < 1f)
                {
                    entry.Apply(Mathf.LerpUnclamped(entry.From, entry.To, OverlayEasing.Apply(entry.Ease, t)));
                    continue;
                }
                _entries.RemoveAt(i);
                entry.Apply(entry.To);
                entry.Done?.Invoke();
            }
        }
    }
}
