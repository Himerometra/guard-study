# 验收记录的适用版本

`core-v1.txt` 是本次离线词库版 1.0 的实际核心验收结果：在 Linux/.NET 8 上运行，共 21 组通过。报告附参与测试的源码 SHA-256；Windows 发行包的构建报告另附全部 C# 源码及程序哈希。

`windows-acceptance.txt`、`media-decoder.txt`、`stronghold-reference.txt` 是上游仓库原有的历史记录，保留供对照。它们不代表本次 1.0 词库版已完成 Windows 实机验收。

本次已执行 Windows 目标编译、安装器生成与发行文件完整性检查；未执行真实 Windows 安装界面、WPF 浮窗、实时游戏捕获和 OCR 联动验收。Windows 用户可运行发行包中的 `RunSelfTest.cmd` 生成当前机器上的独立自检结果。
