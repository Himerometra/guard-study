# Windows 安装包构建

最终用户使用 `GuardStudy-1.0.0-Setup.exe`，双击后在首屏确认非 C 盘安装位置并点击“安装”。安装包自带离线词库，无需 Python、Visual Studio、NSIS 或联网获取词条。

## 安装器行为

- 中文 Unicode 界面，当前用户安装，`RequestExecutionLevel user`。
- 默认优先 `G:\guard-study`，随后检查 D、E、F 和其他非 C 盘固定磁盘；只选择可写目录。
- 接续已经登记的安装位置，可在首屏更换目录。
- 显式传入 `/D=G:\目标目录` 时优先使用该路径，并执行相同的非 C 盘、可写和运行实例检查。NSIS 要求 `/D=` 放在命令行最后。
- 明确拒绝 C 盘、磁盘根目录、不可写目录，以及正在运行的目标安装实例。
- Windows 10 1903（内部版本 18362）或更新版本，64 位系统，.NET Framework 4.8 或更新版本。
- 创建当前用户桌面和开始菜单快捷方式，在 Windows 应用列表登记卸载入口。
- 升级覆盖程序文件；安装包从不包含 `data`、`data-test`。
- 卸载按构建时生成的文件清单逐一删除程序文件；只用非递归 `RMDir` 删除空目录。学习进度、自定义词库、校准及其他未列入安装清单的文件均保留。
- 未使用代码签名证书，Windows 可能显示未知发布者。请核对发布方给出的文件 SHA-256。

原先使用便携版的用户，在安装首屏选择原便携目录，即可接续原目录的 `data`。若选择新目录，旧目录及旧学习记录会保留；需要先关闭程序，再手动将旧目录的 `data` 复制到新目录。安装器不会自动删除旧目录或自行迁移其他路径的数据。

## 在 Windows 上运行一键验收

先关闭卫戍补课，然后双击安装目录中的 `RunSelfTest.cmd`。脚本会顺序等待 `--self-test` 和 `--self-test-restart` 两个 GUI 进程退出，显示返回码并打开 `data-test\result.txt`。测试使用独立的 `data-test`，不读写正式 `data\live` 学习记录。测试期间应保留 Windows 桌面会话，不要手动关闭测试窗口或切换焦点。

该脚本是提供给 Windows 用户执行的验收入口；随包附带脚本不表示已经完成 Windows 实测。

## 在 Linux x64 上复现

需要 Python 3.11.8 或更新版本（支持 tarfile 的 data filter）、`dpkg-deb`，以及 Debian 13 相当版本的 glibc、libstdc++ 和 zlib。

```bash
python3 scripts/bootstrap_cross.py
python3 scripts/build_cross.py
```

也可以用 `--toolchain /absolute/path` 指定构建依赖目录。所有下载均来自 Microsoft 或 Debian 官方地址，版本和 SHA-256 固定于 `bootstrap_cross.py`。构建工具不会进入最终用户安装包。

交叉构建使用官方 Roslyn 4.12.0 编译器和官方 .NET Framework 4.8 引用程序集，目标为 Windows x64 WPF。两个现有原生库 `GuardStudy.Capture.dll` 和 `GuardStudy.Ocr.dll` 从仓库原便携发行包中提取复用；这两个库对应的图像捕获/OCR 源码没有因为词库扩展而修改。新的托管 EXE 由当前源码重新编译，不复用旧 EXE。

输出包括：

- `dist/GuardStudy-1.0.0/`：便携程序文件。
- `dist/GuardStudy-1.0.0-Portable.zip`：便携压缩包。
- `dist/GuardStudy-1.0.0-Setup.exe`：NSIS Windows 安装程序。
- `dist/BUILD_REPORT.json`：编译工具、原生库来源、产物架构、文件 SHA-256 和验证范围。
- `.local/cross-build/compile.log`、`installer.log`：实际编译日志。

NSIS 的安装器引导 EXE 为 x86 Unicode，可在 64 位 Windows 下运行；安装的 WPF 应用和原生库均为 AMD64。二者架构不同是正常的。

## 验证范围

Linux 上可以完成源码编译、PE 架构校验、文件清单和数据文件验证，以及独立的核心逻辑测试。Windows 真实桌面上的首次安装、升级、卸载、WPF 展示、游戏窗口捕获和 OCR，仍需要在 Windows 上执行对应验收。`BUILD_REPORT.json` 不把交叉编译成功标记为 Windows UI 验收通过。
