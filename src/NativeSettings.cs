using System;

using FairyGUI;
using FairyGUI.Utils;
using UnityEngine;

namespace RoomTitle.Modules.CustomRoom
{
    // Keep custom objects outside the game's resource-keyed row pool.
    internal sealed class NativeSettings : IDisposable
    {
        private readonly GList list;
        private readonly GComponent home;
        private readonly int index;
        private readonly float x, y, height;
        private sealed class SettingsList : GList
        {
            internal void EnableScrolling()
            {
                byte[] config = {1,2,0,0,0,20,0,255,254,255,254,255,254,255,254};
                SetupScroll(new ByteBuffer(config, 0, -1));
                scrollPane.mouseWheelEnabled = true;
                scrollPane.touchEffect = true;
            }
        }
        private readonly SettingsList viewport = new SettingsList();
        private readonly GComponent options = new GComponent();
        private readonly GComponent title = new GComponent();
        private readonly GComponent block;
        private readonly float scale;

        private NativeSettings(GList list, GComponent block, float scale)
        {
            this.list = list;
            this.block = block;
            this.scale = Mathf.Max(.05f, scale);
            home = list.parent;
            index = home.GetChildIndex(list);
            x = list.x;
            y = list.y;
            height = list.height;
        }

        internal static NativeSettings TryMount(GList list, GComponent block, float scale, float left)
        {
            if (list == null || list.parent == null || list.scrollPane != null || list.height < 1f) return null;
            var view = new NativeSettings(list, block, scale);
            var oldParent = block.parent;
            try
            {
                view.Mount(left);
                return view;
            }
            catch (Exception ex)
            {
                if (block.parent != oldParent) oldParent.AddChild(block);
                block.SetScale(1f, 1f);
                view.Dispose();
                RoomLog.WarnOnce("原生滚动不可用", "原生滚动不可用，回退到兼容布局：" + ex.Message);
                return null;
            }
        }

        private void Mount(float left)
        {
            float origin = Mathf.Min(x, left);
            float width = Mathf.Max(x + list.width + 110f, left + block.width / scale) - origin;
            viewport.name = "RoomTitleSettings";
            viewport.layout = ListLayoutType.SingleColumn;
            viewport.autoResizeItem = false;
            viewport.scrollItemToViewOnClick = false;
            viewport.lineGap = 18;
            viewport.SetXY(origin, y);
            viewport.SetSize(width, height);
            viewport.EnableScrolling();
            options.SetSize(width, height);
            title.SetSize(width, block.height / scale);
            viewport.AddChild(options);
            viewport.AddChild(title);
            home.AddChildAt(viewport, index);
            options.AddChild(list);
            list.SetXY(x - origin, 0f);
            title.AddChild(block);
            block.SetScale(1f / scale, 1f / scale);
            block.SetXY(left - origin, 0f);
            Refresh();
        }

        internal void Refresh()
        {
            if (viewport.isDisposed || list.isDisposed) return;
            list.EnsureBoundsCorrect();
            float bottom = 0f;
            for (int i = 0; i < list.numChildren; i++)
            {
                var row = list.GetChildAt(i);
                if (row.visible) bottom = Mathf.Max(bottom, row.y + row.height);
            }
            if (Mathf.Abs(options.height - bottom) > .5f) options.height = bottom;
            if (Mathf.Abs(list.height - bottom) > .5f) list.height = bottom;
            title.height = block.height / scale;
            viewport.EnsureBoundsCorrect();
        }

        public void Dispose()
        {
            if (viewport.isDisposed) return;
            if (!home.isDisposed && !list.isDisposed && list.parent == options)
            {
                home.AddChildAt(list, Math.Min(index, home.numChildren));
                list.SetXY(x, y);
                list.height = height;
            }
            if (viewport.parent != null) viewport.parent.RemoveChild(viewport, false);
            viewport.Dispose();
        }
    }
}
