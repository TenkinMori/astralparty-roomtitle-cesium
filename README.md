# 自定义房间名字 1.1.3

Windows 版吉星派对，使用 CesiumLoader SDK 4.1.11 编译。源自 TenkinMori 的 OptiEngine CustomRoom 模块，保留 MIT 许可。

## 安装和使用
退出游戏。将客户端压缩包里的 RoomTitle 文件夹解压至 AstralParty_ModLoader\mods\，确认路径为 mods\RoomTitle\RoomTitle.dll。请避免同时加载 OptiEngine 内置房名模块，两者会操作同一组控件。启动后等待约 10 秒。
房主进入房间设置，填写房间名并点确定。上限为 12 个 UTF-16 代码单元，部分表情占两位。清空后点确定恢复默认显示。其他玩家刷新房间列表查看。配置独立保存在 mods\RoomTitle\config.json，不自动迁移旧设置。

## 房名同步

原版客户端看不到自定义房名。可通过 Steam 大厅共享，也可以请一位有服务器的朋友部署中转。玩家只需要客户端包。

**招募中转服务维护者**　如果你愿意帮忙部署和维护，请查看[服务端源码和部署说明](https://github.com/TenkinMori/astralparty-roomtitle-cesium/tree/main/server)，在仓库 Issues 里留言。请勿公开任何密码、密钥或私网地址。

### 玩家填写地址

首次启动后，打开游戏目录下的 AstralParty_ModLoader/mods/RoomTitle/config.json，修改已有的两个键，保留其他设置。下面是配置片段，示例域名请换成部署者提供的基础地址。

```json
{
  "customRoom.relayEnabled": true,
  "customRoom.relayUrl": "https://relay.example.com"
}
```

地址不用加 /api。所有参与者填写同一地址。新版默认留空，留空或关闭 relayEnabled 时不请求中转。旧版配置会保留，如果仍填着 http://127.0.0.1:8790，请替换或清空。仅本机使用时，将 customRoom.shareName、customRoom.shareSteam、customRoom.relayEnabled 都设为 false。

## 编译
源码包不含游戏或 SDK 程序集。用 dotnet build src -c Release 编译。引用目录默认 D:\OptiEngine，可通过 -p:ReferenceRoot=D:\MyRefs 指定包含 lib\CesiumLoader.SDK.dll 和 refs\game\ 下各引用程序集的目录。运行时无需 OptiEngine。可选服务端用 dotnet build server -c Release 编译。


## 1.1.3 原生滚动
创建房间页和房间内设置页使用同一个原生 FairyGUI 纵向滚动容器。房间名在设置项下方，内容超出可视区域时用滚轮或按住拖动。原设置列表继续由游戏管理。原生容器不可用时尝试兼容布局。无需私服补丁。
升级时退出游戏，覆盖原 RoomTitle 文件夹内的 DLL、同名 JSON 和 icon.png，保留 config.json。请勿同时安装两个版本。

版本 1.1.3 的 Release 构建默认关闭开发日志。主要故障按类别每次加载最多提示一次，外层网络与界面异常合计最多提示三次。需要详细诊断时用 dotnet build src -c Debug。
