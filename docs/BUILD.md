# 构建说明

## GUI

在仓库根目录执行 `pwsh -NoProfile -File scripts/Build-Exporter-Gui.ps1 -RunFixtureTest`。
NuGet 自动还原 WPF-UI 4.3.0。`src/WuwaHeaderProbe/lib` 是已有 .NET 诊断组件依赖。
GUI 内嵌网页来自 `src/WuwaAchievementManager/web`，目录来自 `web/data/data.js`，桥接来自 `native/win-x64`。
公开副本只调整了两个项目文件的资源路径，没有放宽门禁或改动捕获逻辑。
修改网页代码后将相应文件同步到 `web`，保持直接浏览入口与内嵌入口一致。

构建脚本中的 `-CopyToArtifact` 为历史开发选项；普通构建不需要。
SDK 11.0.100 可能报告 NETSDK1236（Probe runtimeconfig旁车过滤）；本次隔离单EXE及合成捕获实际通过，不代表零警告。

## 桥接

`pwsh -NoProfile -File src/WuwaAchievementBridge/build_stack_capture.ps1`

输出在该项目 `bin/Release/win-x64`。重编译产生的新DLL必须审核后同步资源文件、`RuntimeBridge.cs`的长度/哈希及配置，不能关闭验证。
当前分发桥接为9216字节，SHA256：
`B57CB9137F974AF42AEB733C9C6893CC49BEBD89183275DC05BAC411A8C0A474`。

## 离线管理器

```powershell
dotnet publish src/WuwaAchievementOfflineGui/WuwaAchievementOfflineGui.csproj -c Release -r win-x64 --self-contained false
```

## 网页目录更新

`src/WuwaAchievementManager/build_manager.py --help` 查看数据构建器参数。
完整重建需要匹配版本的本地ConfigDB、中文语言库以及核对过的外部目录快照，这些游戏文件/私人快照没有随公开仓库分发。
已提供可直接使用的3.8空档案目录；不要向仓库上传自己的原始JSON以补齐缺失输入。

## 验证范围

本地交接项目已有3.6/3.7回归样本与3.8实机记录，原件保持私有。公开仓库只提供合成回归，不伪装成公开包含全部实机证据。
`npm test` 运行完整网页脚本的离线DOM测试；GUI构建脚本运行捕获核心self-test、隔离单文件测试及本地Hook→DLL→命名管道→JSON链路。测试不等于对每个游戏热更新的实机保证。
