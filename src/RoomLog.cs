using CesiumLoader.SDK.Logging;
using System.Collections.Generic;

namespace RoomTitle.Modules
{
    internal static class RoomLog
    {
        private static ModLogger logger;
        private static readonly HashSet<string> warned = new HashSet<string>();

        internal static void Reset(ModLogger value)
        {
            logger = value;
            warned.Clear();
        }

        [System.Diagnostics.Conditional("DEBUG")]
        internal static void Info(ModLogger target, string message) => target?.Info(message);

        internal static void WarnOnce(string category, string message)
        {
            if (logger != null && warned.Add(category)) logger.Warn(message);
        }
    }
}
