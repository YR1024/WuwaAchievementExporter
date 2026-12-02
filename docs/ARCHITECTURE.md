# 当前架构

官方启动器 → 精确核验游戏EXE → WH_GETMESSAGE窗口线程Hook → 原生DLL观察24字节OnRecResp栈帧 → 完整protobuf校验 → 命名管道 → C#解析 → 原始JSON。

3.8 InfoResponse编号19753，组列表字段12、星声10、完成数2。映像大小/SHA256和桥接SHA256见 `config/capture-3.8.json`；未知映像拒绝。

WPF GUI只在开始捕获时请求权限；桥接在随机目录释放并核对固定哈希。EXE内嵌空进度网页，用户capture不内嵌通用发行版。

网页为纯静态HTML/CSS/JS，通过localStorage保存手动状态。桌面入口把最新捕获与内容哈希写入用户目录 `data/latest-capture.js`，按新哈希导入一次；两个入口使用相同地址。领取数、星声及累计进度随导入保存，未知进度不假装为0次。

七组互斥成就折叠计数，1303个公开ID对应1296项。游戏200141与Tracker201541为同一项ID别名；泰缇斯按独立serial_number映射，不把游戏ID冒充目标编号。
