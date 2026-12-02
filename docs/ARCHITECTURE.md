# 工程架构

`PinchInputState` 将 SDK 和鼠标模拟输入送入左右手独立的 `PinchInputModel`。有效捏合驱动 `PinchSceneController` 的照片、汇聚、展开、展示和收拢。失追中断当前提交。空间 UI 用相机下的纹理面片绘制。

UGS 嵌入包在 Built-in 相机渲染路径中分配排序与视图缓冲并绘制高斯。Android 通过 Rokid UXR 和 OpenXR MultiPass 获取位姿与双眼输出。构建回调选用锁定 SDK 自带的 loader AAR。探针分别检查普通几何、粒子、Compute、排序、渲染、立体和输入。
