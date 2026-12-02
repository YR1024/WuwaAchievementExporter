# 公开副本验证（2026-12-03）

- `npm ci --ignore-scripts`、`npm test`：合成网页回归通过。
- `pwsh -NoProfile -File scripts/Build-Exporter-Gui.ps1 -RunFixtureTest`：构建成功，捕获核心self-test、网页释放/导入标记、隔离单EXE运行及3.8合成Hook捕获通过（4组/24条、汇总星声160/完成24）。
- 构建保留SDK的NETSDK1236警告，隔离单文件测试实际通过。
- 目录1303个公开ID、1296项、3.8新增26项；账号完成/领取/时间/次数均为空，latest-capture为null。
- 原项目已有本机3.8真实捕获与旧版本回归。公开副本不分发个人样本，不宣称公开测试包含私人样本，也不宣称本次重新启动过游戏。
- 对Git暂存内容检查了私人用户目录、常见GitHub令牌/私钥以及被禁止的文件路径。原项目数据没有删除或改写。
