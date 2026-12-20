# OptiRelay 房名中转服务源码

这份源码供协助部署的维护者使用。玩家只需在 Mod 配置里填写你提供的基础地址。服务不依赖游戏、CesiumLoader 或客户端源码。

## 运行与验证

安装 .NET 9 SDK，在本目录执行以下命令。默认仅监听本机。

```sh
dotnet build OptiRelay.csproj -c Release
dotnet run --project OptiRelay.csproj -c Release --no-build -- --port 8790
```

在另一终端访问 http://127.0.0.1:8790/health，正常返回以 OK 开头。程序需要对输出目录有写权限，房名存入同目录的 rooms.txt，24 小时未更新会过期。使用进程管理器长期运行时可用 dotnet bin/Release/net9.0/OptiRelay.dll --port 8790。

## 给其他玩家使用

建议仅供可信群组通过受限网络访问。服务本身没有鉴权，能访问接口的人可以读取、改写或删除房名。客户端的房主判断不能代替服务端身份验证。不要将 8790 直接对公网开放。

如使用反向代理，将上游设为 http://127.0.0.1:8790，转发时将 Host 设为 127.0.0.1:8790，保留路径和请求体。为访问者配置 HTTPS、网络访问限制和请求限速。仅需对客户端开放 POST /api/publish 和 POST /api/query。将首页、/api/all 和 /health 留给维护者。

把基础地址（例如 https://relay.example.com）交给玩家，不带 /api。让房主保存一个测试房名，另一位玩家刷新房间列表验证。排查时可以先关闭双方的 customRoom.shareSteam，避免混淆同步来源。
