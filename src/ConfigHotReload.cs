using System;
using CesiumLoader.SDK.Configuration;

namespace RoomTitle.Modules
{
    /// <summary>
    /// 配置变更轮询：盯 <c>ModConfig.Revision</c>。
    ///
    /// SDK 只在配置文件被外部改动时（ModHost.CheckConfigsOnMainThread → ReloadIfChanged 成功）
    /// 回调 OnConfigChanged；面板里 Set + SaveIfDirty 只推进 Revision，不会触发回调
    /// （ModConfig 里写明「Set/Save 不触发, 避免回调自触发」）。所以模块自己每秒看一次 Revision，
    /// 变了就当配置热重载处理，面板改开关才能立刻生效。
    /// </summary>
    internal sealed class ConfigHotReload
    {
        private readonly ModConfig _config;
        private long _seen;

        internal ConfigHotReload(ModConfig config)
        {
            _config = config;
            _seen = config != null ? config.Revision : 0;
        }

        /// <summary>Revision 变化时调用 apply，返回是否真的重载过。</summary>
        internal bool Poll(Action apply)
        {
            if (_config == null || apply == null) return false;
            long revision = _config.Revision;
            if (revision == _seen) return false;
            // 先记账再回调：回调里可能再 Set/Save，Revision 会继续涨，不能让它每次都重入。
            _seen = revision;
            apply();
            _seen = _config.Revision;
            return true;
        }
    }
}
