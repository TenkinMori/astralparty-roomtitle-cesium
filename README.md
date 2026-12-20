# 自定义房间名字 1.1.2

Windows 版吉星派对，使用 CesiumLoader SDK 4.1.11 编译。源自 TenkinMori 的 OptiEngine CustomRoom 模块，保留 MIT 许可。

## 安装和使用
退出游戏。将客户端压缩包里的 RoomTitle 文件夹解压至 AstralParty_ModLoader\mods\，确认路径为 mods\RoomTitle\RoomTitle.dll。请避免同时加载 OptiEngine 内置房名模块，两者会操作同一组控件。启动后等待约 10 秒。
房主进入房间设置，填写房间名并点确定。上限为 12 个 UTF-16 代码单元，部分表情占两位。清空后点确定恢复默认显示。其他玩家刷新房间列表查看。配置独立保存在 mods\RoomTitle\config.json，不自动迁移旧设置。

## 同步
原版客户端不会显示自定义房名。默认沿用原模块的建房请求处理、Steam 大厅键 OptiEngine.RoomName 和中转协议。仅本机使用时请将 customRoom.shareName、customRoom.shareSteam、customRoom.relayEnabled 均设为 false。
不用中转时可单独关闭 customRoom.relayEnabled。若使用中转，在一台有 .NET 9 运行时的电脑上解压独立服务端包，运行 OptiRelay.exe，默认只监听本机 http://127.0.0.1:8790。该地址仅供本机测试。多人使用时可在受信任的隔离局域网中用 OptiRelay.exe --any，所有人将 customRoom.relayUrl 设为同一服务地址。服务使用明文 HTTP，无鉴权，可被他人改写房名，请勿暴露到公网。

## 编译
源码包不含游戏或 SDK 程序集。用 dotnet build src -c Release 编译。引用目录默认 D:\OptiEngine，可通过 -p:ReferenceRoot=D:\MyRefs 指定包含 lib\CesiumLoader.SDK.dll 和 refs\game\ 下各引用程序集的目录。运行时无需 OptiEngine。可选服务端用 dotnet build server -c Release 编译。


## 1.1.2 原生滚动
创建房间页和房间内设置页使用同一个原生 FairyGUI 纵向滚动容器。房间名在设置项下方，内容超出可视区域时用滚轮或按住拖动。原设置列表继续由游戏管理。原生容器不可用时尝试兼容布局。无需私服补丁。
升级时退出游戏，覆盖原 RoomTitle 文件夹内的 DLL、同名 JSON 和 icon.png，保留 config.json。请勿同时安装两个版本。

版本 1.1.2 的 Release 构建默认关闭开发日志。主要故障按类别每次加载最多提示一次，外层网络与界面异常合计最多提示三次。需要详细诊断时用 dotnet build src -c Debug。
