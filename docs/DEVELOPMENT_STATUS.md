# 开发状态

本地 RC1 完成 APK 构建、验签及 Windows 基础玩法回归。公开基线提供合成素材与渲染和输入代码。公开源码的编译和空缓存验证以发布记录为准。

佩戴测试需验证设备启动、双眼合成、Compute 和高斯、真实左右手、空间稳定、窄视场布局和帧时间。单独记录用户的左右眼观察和设备日志。构建成功和已安装状态各自独立。

## M9.2 native hand tracking candidate

This branch adds Rokid OpenXR Support, gates the official RKInput startup on device readiness, and consumes current SDK tracking and classified pinch edges. The scoped hand panel and controller diagnostics report separate input sources. On-device hand data, pinch-driven reveal, and stereo verification remain pending. The public project continues to use synthetic assets.

## M9.3 spatial placement candidate

The world-space stage captures the release pose, keeps asset basis conversion separate from scale, and moves the Gaussian from the palm to a fixed view-aligned position. A second layer drives opacity and size through the existing reveal shader while preserving Gaussian center positions. The public build comparison uses the synthetic sample and needs separate headset visual validation.
