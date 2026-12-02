# 构建与测试

准备 Unity 2022.3.62f3c1、Android Build Support、JDK 11 与 NDK 23.1.7779620。工程位于 `unity/PinchDropAR`。用 ASCII 路径打开，允许 UPM 根据清单和锁文件恢复官方包。已签出的 Built-in 工程含 Main 与 GestureProbe。请先用 Main 和 Vulkan 进行桌面模拟，再用 Unity Test Runner 执行 EditMode。

Windows PowerShell 从仓库根运行 `tools/m9_build_android.ps1 -CandidateOutput <ASCII绝对路径/输出.apk>`。若 Unity 位于其他目录，直接用 Unity CLI 调用 `PinchDrop.EditorTools.BuildApk.Run`，并在 Editor 的 External Tools 里配置 Android 工具链。验收要求包括验签、读取包名和版本、检查 APK 里的 ARM64 Rokid API、yuv 与 OpenXR loader，以及留存构建日志。该公开工作区的构建物使用程序化样本。

若 UPM 在空 Library 中报 `path argument must be of type string`，保留 Editor 日志并用单依赖空工程区分环境和项目。冷环境没有通过前，记录 `BLOCKED_TOOLCHAIN`。仅用已签出的 Main 测试样本，无需重建私有 PLY 数据流水线。
