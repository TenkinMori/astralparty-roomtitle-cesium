# 自定义房间名字 1.2.0

Windows 版吉星派对，使用 CesiumLoader SDK 4.1.11 编译。源自 TenkinMori 的 OptiEngine CustomRoom 模块，保留 MIT 许可。

## 安装和使用
退出游戏。将客户端压缩包里的 RoomTitle 文件夹解压至 AstralParty_ModLoader\mods\，确认路径为 mods\RoomTitle\RoomTitle.dll。请避免同时加载 OptiEngine 内置房名模块，两者会操作同一组控件。启动后等待约 10 秒。
房主进入房间设置，填写房间名并点确定。上限为 12 个 UTF-16 代码单元，部分表情占两位。清空后点确定恢复默认显示。其他玩家刷新房间列表查看。配置独立保存在 mods\RoomTitle\config.json，不自动迁移旧设置。

## 房名审核

新房名需要 OptiRelay 1.1.0 或更新版本。先请维护者按照服务端源码包内的 README 部署服务并填写地址。词库只在服务端读取。用户点击「确定」会将候选房名提交给配置的服务，请只使用信任的服务。

创建前请点击「确定」，等提示审核通过再建房。未经确认的草稿不会自动保存，直接建房沿用已审核的名称或默认名。重启客户端后，上次保存的名字需要重新确认。房间内限房主改名。命中敏感词、未配置服务或 8 秒超时均不保存新名字。清空可恢复默认房名。

审核通过后本地保存，实际中转上传时还会再次校验。审核服务开启时，列表只显示中转返回的房名。原版客户端无法显示自定义房名。

### 玩家填写地址

默认已指向社区公益中转 `https://rt.hiynet.com`（支持自动区服隔离 CN / INT 与 JSON v1 协议）。如需切换到自建中转（例如 `OptiRelay`），打开游戏目录下的 `AstralParty_ModLoader/mods/RoomTitle/config.json`，修改已有键并保留其他设置：

```json
{
  "customRoom.relayEnabled": true,
  "customRoom.relayUrl": "https://rt.hiynet.com",
  "customRoom.relayProtocol": "auto",
  "customRoom.relayRegion": "auto"
}
```

地址不用加 `/api`。所有同服参与者填写同一地址。`customRoom.relayProtocol` 默认 `auto`：优先请求结构化 JSON v1（`/api/roomtitle/v1/*`），当连接自建 `OptiRelay` 等纯文本服务端返回 404/405 时自动降级为 `/api/check|publish|query` 兼容协议；`customRoom.relayRegion` 默认 `auto` 按客户端自动区分国服（`cn`）与国际服（`int`）。将 `customRoom.relayUrl` 留空或关闭 `relayEnabled` 时不请求中转。关闭中转后不能保存新的自定义房名。

## 编译
源码包不含游戏或 SDK 程序集。用 dotnet build src -c Release 编译。引用目录默认 D:\OptiEngine，可通过 -p:ReferenceRoot=D:\MyRefs 指定包含 lib\CesiumLoader.SDK.dll 和 refs\game\ 下各引用程序集的目录。运行时无需 OptiEngine。可选服务端用 dotnet build server -c Release 编译。


## 原生滚动
创建房间页和房间内设置页使用同一个原生 FairyGUI 纵向滚动容器。房间名在设置项下方，内容超出可视区域时用滚轮或按住拖动。原设置列表继续由游戏管理。原生容器不可用时尝试兼容布局。无需私服补丁。
升级时退出游戏，覆盖原 RoomTitle 文件夹内的 DLL、同名 JSON 和 icon.png，保留 config.json。请勿同时安装两个版本。

版本 1.2.0 的 Release 构建默认关闭开发日志。主要故障按类别每次加载最多提示一次，外层网络与界面异常合计最多提示三次。需要详细诊断时用 dotnet build src -c Debug。
