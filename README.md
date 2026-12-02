# 鸣潮成就导出器 · Wuwa Achievement Exporter

轻松导出成就，记录你的索拉里斯旅程。

Windows 浅色 WPF 桌面导出器，内置离线成就管理网页。目前适配经过核验的 **鸣潮 3.8 游戏映像**；不是任意版本通用导出器。

## 下载与使用

从 [Releases](https://github.com/YR1024/WuwaAchievementExporter/releases/latest) 下载 `WuwaAchievementExporter-3.8.exe`。

需要 Windows x64、[.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0)（不是仅安装普通 .NET Runtime）。EXE 不捆绑运行环境。

1. 完全退出游戏，打开导出器。
2. 选择官方 `launcher.exe` 和 JSON 保存目录，点击“开始导出”并确认 Windows 权限提示。
3. 从官方启动器正常登录游戏，等待捕获成功。
4. 成功后可选择导入并打开网页；“查看本地成就”始终可用。

网页支持一级分类折叠、搜索与筛选、手动勾选、已知累计进度、可读备份、WuWa Tracker 和泰缇斯格式导出。新捕获自动导入一次；刷新保留手动修改。

也可以直接打开仓库中的 `web/index.html`，手动导入已有 JSON。网页为 **3.8 空进度目录**（1296项），不包含任何账号数据。

## 构建与测试

需要 .NET 8 或更高版本 SDK、PowerShell 7。编译原生桥接另外需要 Visual Studio C++ x64 工具集。

```powershell
pwsh -NoProfile -File scripts/Build-Exporter-Gui.ps1 -RunFixtureTest
```

默认输出 `work/build/exporter-gui-3.8-release/鸣潮成就导出器.exe`。
脚本包含捕获核心自检、单EXE隔离测试和合成窗口Hook捕获；**不会启动游戏或使用账号**。

```powershell
npm ci
npm test
```

网页测试使用合成数据，验证导入、刷新、进度、手动勾选及两个站点的导出映射。详情见 [构建说明](docs/BUILD.md)。

## 项目结构

| 路径 | 内容 |
| --- | --- |
| `src/WuwaAchievementGui` | WPF GUI、内嵌网页与受校验桥接释放 |
| `src/WuwaHeaderProbe` | 映像门禁、控制器、协议解析及自检 |
| `src/WuwaAchievementBridge` | 原生响应栈捕获桥接源码 |
| `src/WuwaAchievementFixture` | 本地合成捕获窗口 |
| `src/WuwaAchievementManager` | 网页源码与数据构建器 |
| `src/WuwaAchievementOfflineGui` | 仅管理已有JSON的离线桌面入口 |
| `native/win-x64` | 供可重复验证使用的已核验桥接DLL |
| `web` | 可直接使用的空进度网页与公开成就目录 |
| `config` | 3.8映像、协议和桥接指纹 |

## 版本与安全边界

- 保留 EXE 大小与 SHA-256 严格校验。游戏更新后必须验证新 profile，**不要删除门禁硬兼容**。
- 已完成本机3.8实机捕获及合成回归；不同热更新可能改变映像，不能保证所有同名3.8构建都适用。
- 仅在开始导出时提权。使用窗口消息Hook观察响应参数，不改写游戏文件；第三方工具使用风险需自行评估。
- 源码保留早期研究模块，但当前成功路径是响应栈捕获；不应把旧的内存扫描、StartupHook、临时PAK路线当作已验证入口。
- 本项目为非官方工具，与游戏发行方无隶属关系。

## 公开范围与第三方内容

本仓库是本地开发项目的公开整理副本，不是完整私人交接包。**不上传个人captures、完成时间、运行日志、私人交接历史、游戏数据库/程序集、AES密钥或临时提取工具**。这些文件在原电脑中保持不变。

成就目录来源链接保存在 `web/data/data.js`，包括游戏官方百科、WuWa Tracker、泰缇斯；游戏内容及第三方内容的权利归各自权利人。
保留的第三方声明见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)。尚未为项目自有代码指定整体开源许可证；公开可见不代表授予任意再许可权。
