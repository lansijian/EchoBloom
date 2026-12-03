# V2 技术资产清单

| 模块 | V2 用途 | 证据 |
| --- | --- | --- |
| Android/OpenXR BuildApk、RokidLoaderPackaging、包锁 | 复用版本绑定思路、同名 AAR 修补和 APK 身份门禁 | BUILD，V1 APK 已核验 |
| RKInput 启动、Rokid OpenXR Support、CAMERA | 复用原生采样与权限时序，按 V2 管线核对 | DEVICE，真实 Max Pro 启动及手部输入 |
| 左右手 pose、关节、边沿、采样失效 | 改编为 V2 输入契约，输入来源分别标识 | DEVICE 原生右手；DESKTOP 模型回归 |
| HandProbe 官方样例 | 查阅授权安装和独立试验，识别近场抓取所需机制 | BUILD 和 DEVICE 采样；通用刚体抓取待实现 |
| 离线诊断与 ADB 取证 | 保留 Build ID、已持有对象-玩家运动状态、阶段帧时和日志持久化 | DEVICE，单线回收已验证 |
| 中文 QuadHud 与文案源 | 复用 Glyph 覆盖、透明纹理和窄视场回归方法，界面按新玩法制作 | DESKTOP 和 BUILD，舒适可读性待实测 |
| UGS 导入、坐标、反射、资源生命周期 | 借鉴实验和可验证诊断，用于环境层 | STATIC、DESKTOP、BUILD；M9.4 体验 FAIL |
| 稳定的世界根与实际头姿隔离 | 保留坐标职责，另做普通网格和虚拟移动试验 | DEVICE 会话头姿和固定根日志；视觉验收待做 |

退出 V2 主线的内容包括照片选片、散点汇聚、掌心到展台、逐点展开与收拢、单图近距探索和绑定旧流程的新手引导。Python 原型与 Lost Waterfall 分支作为历史研究资产保留。真实方向键移动、通用近场抓取、V2 场景、日落计数与重光照属于后续开发。
