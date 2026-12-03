# V2 开源研究索引

2026 年 12 月 3 日，用 Git 读取各仓库默认分支 HEAD，再核对对应 README、包声明或 LICENSE。工具链为上游记录。Rokid 风险为对文档和项目基线的推断，需在隔离验证中实测。

| 入口与固定 Commit | 许可与工具链 | 可借鉴模块及 Rokid 风险 |
| --- | --- | --- |
| [《小王子：星辰之旅》站点](https://littleprince.dev/) | 展示站，未确认 Sac 对应的正式开源仓库、Commit 或可导入许可。站点要求桌面 Chrome 或 Edge | 观察叙事节奏和星球漫游。仅作产品参考 |
| [MMMvinki/little-prince-planet-world](https://github.com/MMMvinki/little-prince-planet-world/tree/55074502e9ff046010f1ccdf1d39ad3dcdbf25fa) | [MIT](https://github.com/MMMvinki/little-prince-planet-world/blob/55074502e9ff046010f1ccdf1d39ad3dcdbf25fa/LICENSE)，Node 22.13+、pnpm、React、Three.js 0.185、Blender 4.5/GLB | 星球漫游、物品挂点、模块化布景。网页项目，输入、碰撞和相机控制需 Unity/XR 实现，角色与模型另查权利 |
| [hhxpoint/petit-prince-starlight](https://github.com/hhxpoint/petit-prince-starlight/tree/7926ef740e08f671f2ab340e0c2bf6b81e3b8917) | [MIT](https://github.com/hhxpoint/petit-prince-starlight/blob/7926ef740e08f671f2ab340e0c2bf6b81e3b8917/LICENSE)，Node 20+、npm 10+、Three.js r170、TypeScript、Vite | 任务、存档、星球章节、性能分档。Web/微信/Electron 交付架构不提供 Rokid 原生支持 |
| [splatxr/SplatXR](https://github.com/splatxr/SplatXR/tree/59d7bca2c6797bbc63293f22d97268c7514b262e) | [MIT](https://github.com/splatxr/SplatXR/blob/59d7bca2c6797bbc63293f22d97268c7514b262e/LICENSE)，Unity 2022.3+，上游主要测试 Unity 6.2 | 观察 splat renderer、LoD、mesh physics、局部特效与 blending。Quest 3/Apple Vision Pro 的结果无法直接判定 Rokid 支持 |
| [SplatXR 官方文档](https://splatxr.github.io/docs/index.html) | 独立文档入口，工程版本对应上方 SplatXR。文档部署 Commit 未确认 | 阅读渲染与 mesh-augmented physics。重测 Built-in、Rokid MultiPass 和 Android 内存 |
| [aras-p/UnityGaussianSplatting](https://github.com/aras-p/UnityGaussianSplatting/tree/0cc0bf8bb0e9af75ff1c002592024f86057ced58) | [MIT](https://github.com/aras-p/UnityGaussianSplatting/blob/0cc0bf8bb0e9af75ff1c002592024f86057ced58/LICENSE.md)，BiRP 示例 Unity 2022.3，URP/HDRP 示例 Unity 6；D3D12、Metal、Vulkan | 参考现行 PLY/SPZ、排序和合成路径。当前上游与锁定 UGS 1.1.2 有代际差异。DX11 或 GLES 不作为同等替代，移动设备需单测 |
| [ninjamode/Unity-VR-Gaussian-Splatting](https://github.com/ninjamode/Unity-VR-Gaussian-Splatting/tree/b5d6a353b54f4d9203dcd919596bbb6e4717abee) | [MIT](https://github.com/ninjamode/Unity-VR-Gaussian-Splatting/blob/b5d6a353b54f4d9203dcd919596bbb6e4717abee/LICENSE.md)，0.4.0，Unity 6000.3+、D3D12/Metal/Vulkan | 参考 XR 实例化、注视区域优化和跨模型排序。与当前 Unity 2022.3 基线存在直接依赖冲突 |
| [Enndee/Splatviewer_VR_Android](https://github.com/Enndee/Splatviewer_VR_Android/tree/8926b2326e194fde22b4af794f7dcd7958bd1f14) | [MIT](https://github.com/Enndee/Splatviewer_VR_Android/blob/8926b2326e194fde22b4af794f7dcd7958bd1f14/LICENSE.md)，项目声明 Unity 6000.0.69f1，面向 Android VR | 反查设备文件加载、浏览器、项目设置和资源预算。Quest/Pico 路线无法证明 Station Pro 的路径或立体行为 |
| [sparkjsdev/spark](https://github.com/sparkjsdev/spark/tree/f94964a712e217b7121ae642299fdac6041e5a12) | [MIT](https://github.com/sparkjsdev/spark/blob/f94964a712e217b7121ae642299fdac6041e5a12/LICENSE)，Spark 2.4.0、Three.js/WebGL2，源码构建用 npm 和 Rust/Wasm | 参考 splat 与 mesh 混合及资源装载。网页渲染证据不能外推至 Unity 原生 Android |
| [shaokang-l/Relightable3DGS_Unity_Impl](https://github.com/shaokang-l/Relightable3DGS_Unity_Impl/commit/4aeb96f4cd37e54f398b8c774258d43ca8647457) | 根目录许可未确认，Unity 版本未标明。含上游 Relightable 3DGS 训练属性、导入器和离线可见性 | 仅研究材质分解、预烘焙可见性和环境贴图驱动。训练依赖、派生权利、移动 GPU 和 Rokid 双眼均待验证 |

上述材料只建立研究入口。原有 Unity、UGS 与运行依赖按项目包锁保留。复用前读固定版本的许可和第三方声明，尤其是数据和训练工具。 [素材许可规则](V2_ASSET_LICENSE_POLICY.md)
