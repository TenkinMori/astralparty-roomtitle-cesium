using CesiumLoader.SDK.Mods;
using CesiumLoader.SDK.Manifests;
using RoomTitle.Modules.CustomRoom;
[assembly: ModManifest("自定义房间名字","1.1.3","TenkinMori","创建房间或在房间内设置房名，让安装了本模组的玩家在房间列表中看到它。",
    Permissions = ModPermission.ReadGameState | ModPermission.FileWrite | ModPermission.ModifyGameState |
        ModPermission.UI | ModPermission.Network | ModPermission.InterceptOutgoingRpc,
    SdkVersion = "4.1.11", Platforms = ModPlatform.Windows)]
namespace RoomTitle
{
    public static class ModEntry
    {
        public static void Main() => ModBase.Run(new RoomTitleMod(), 10000, "RoomTitle");
    }
    public sealed class RoomTitleMod : ModBase
    {
        private CustomRoomNameController controller;
        public override string Name => "自定义房间名字";
        public override string Version => "1.1.3";
        public override string Author => "TenkinMori";
        public override string Description => "创建房间或在房间内设置房名，让安装了本模组的玩家在房间列表中看到它。";
        public override void OnLoad()
        {
            controller = new CustomRoomNameController(Config, Log);
            controller.OnLoad();
        }
        public override void OnUpdate() => controller?.OnUpdate();
        public override void OnConfigChanged() => controller?.OnConfigChanged();
        public override void OnUnload()
        {
            controller?.OnUnload();
            controller = null;
        }
    }
}
