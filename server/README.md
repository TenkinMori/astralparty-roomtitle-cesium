# OptiRelay 房名中转服务源码

这份源码供协助部署的维护者使用。玩家只需在 Mod 配置里填写你提供的基础地址。服务不依赖游戏、CesiumLoader 或客户端源码。

## 词库与审核

OptiRelay 1.1.0 搭配 RoomTitle 1.2.0 使用。把 SensitiveWords.txt 与 OptiRelay.csproj 放在同一目录，UTF-8 编码，每行一个词。GitHub 公开包不含词库，请使用自行维护或向项目维护者获取的词表。构建时会复制到程序输出目录。替换输出目录中的词库后重启服务生效，缺失、空词库或无法读取时服务拒绝启动。升级前备份旧 rooms.txt，启动时将跳过不合规的历史记录。

POST /api/check 接受 UTF-8 房名的 Base64 文本，返回 OK、ERR SENSITIVE 或 ERR INVALID。审核请求不保存候选内容。POST /api/publish 仍接收每行 房间号|Base64，空值表示清空。整批校验通过才会写入，任何一项不合规则整批拒绝，旧值不变。审核采用兼容字符归一化、忽略大小写、空白和部分标点后的子串匹配，与原版游戏判定可能不同。

## 运行与验证

安装 .NET 9 SDK，在本目录执行以下命令。默认仅监听本机。

```sh
dotnet build OptiRelay.csproj -c Release
dotnet run --project OptiRelay.csproj -c Release --no-build -- --port 8790
```

在另一终端访问 http://127.0.0.1:8790/health，正常返回以 OK 开头。程序需要对输出目录有写权限，房名存入同目录的 rooms.txt，24 小时未更新会过期。使用进程管理器长期运行时可用 dotnet bin/Release/net9.0/OptiRelay.dll --port 8790。

## 给其他玩家使用

建议仅供可信群组通过受限网络访问。服务本身没有鉴权，能访问接口的人可以读取、改写或删除房名。客户端的房主判断不能代替服务端身份验证。不要将 8790 直接对公网开放。

如使用反向代理，将上游设为 http://127.0.0.1:8790，转发时将 Host 设为 127.0.0.1:8790，保留路径和请求体。为访问者配置 HTTPS、网络访问限制和请求限速。仅需对客户端开放 POST /api/check、POST /api/publish 和 POST /api/query。将首页、/api/all 和 /health 留给维护者。

把基础地址（例如 https://relay.example.com）交给玩家，不带 /api。让房主保存一个测试房名，另一位玩家刷新房间列表验证。排查时可以先关闭双方的 customRoom.shareSteam，避免混淆同步来源。
