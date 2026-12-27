# MMD4Unity

在 Unity 中直接导入 PMX 模型与 VMD 动作、用 Timeline 驱动的 MMD 插件喵。插件自带骨骼求解（FK、付与、IK、Morph）、GPU/CPU 蒙皮、URP 着色器与 Bullet 2.75 物理，不依赖 Unity Animator、SkinnedMeshRenderer 或配对资产喵。

## 环境要求

- Unity 6000.6（当前验证版本 `6000.6.9f1`），Universal Render Pipeline 17.6 与 Timeline 6.6 喵
- 把 `Assets/MMD/` 整个目录（包括全部 `.meta` 文件）复制进 Unity 工程的 `Assets/` 下即可，无需额外配置喵
- Bullet 物理原生库目前提供 macOS（`MmdBullet.bundle`）与 Windows x64（`x86_64/MmdBullet.dll`），其他平台可关闭 `Simulate Physics` 或自行编译喵

## 快速开始

1. **导入 PMX**：把 `.pmx` 拖入 Project 窗口，位于 Assets 内、按相对路径引用的贴图会自动解析喵。导入器可选 Shader Preset（Classic / Stylized Toon / Lit / Unlit）、自定义 Shader 以及是否计算切线喵。
2. **放置角色**：把生成的主对象拖进场景，根节点上已有骨骼层级、`MmdAnimator` 与 `MmdSkinnedMeshRenderer` 喵。根 Transform 可直接调整整体位置、朝向和缩放喵。
3. **导入 VMD 与 Timeline**：把 `.vmd` 拖入工程，然后在场景中创建 `PlayableDirector` 与 Timeline，添加 **Mmd Track** 并把角色的 `MmdAnimator` 绑定到轨道，再把 VMD 拖到轨道或添加 **Mmd Clip** 并在 Motion 字段选择 VMD 喵。支持 Clip In、Speed Multiplier 以及同轨片段重叠的交叉淡化喵。
4. **调整求值**：在 `MmdAnimator` Inspector 中按需开关 `Solve IK`、`Inherit Rotation / Position`、`Apply Morphs` 和 `Simulate Physics`，并查看 Timeline 绑定诊断喵。
5. **渲染**：默认按 URP + Compute Shader 走 GPU 蒙皮（BDEF1/2/4、SDEF、QDEF，支持顶点、UV 与材质 Morph），无 Compute 支持时或开启 `Force CPU` 后走 CPU 路径喵。
6. **URP Renderer Feature**：按需在 URP Renderer Data 中添加 `MmdOutlineRendererFeature`（单独批量绘制描边 pass，避免打断 SRP Batcher）和 `MmdDepthNormalsRendererFeature`（提前请求 Depth / DepthNormals 预通道）喵。

## 导入面板说明

- **PMX**：Inspector 分为 Model / Rig / Materials 三个页签，Materials 页签支持 `Extract Materials...` 与材质重映射，Rig 页签显示骨骼、Morph 与物理统计，底部可展开原始数据与导入诊断喵。
- **命名转译**：导入时会自动把中文与日文骨骼、Morph 和轨道名转译为可用的日文名（OpenCC 简→繁→日），不需要配对文件，转译结果与歧义记录可在资产的 Inspector 中查看喵。
- **VMD**：默认按 CP932 解码，非标准文件可在 Inspector 选择 UTF-8、GBK、CP949 或 Big5 后 Apply；`Full Ik Names` 可切换 IK 名称比较方式喵。
- **材质**：四种 MMD Shader 均由 `MmdShaderGUI` 提供统一面板，可设置表面模式、Toon/Sphere 贴图、Rim 与描边参数喵。
- **MmdSkinnedMeshRenderer**：Inspector 提供网格替换、材质、BlendShapes 滑条、阴影/探针/排序、LOD 与五种蒙皮（BDEF1/2/4、SDEF、QDEF）统计，以及 GPU/CPU 切换、离屏更新等选项喵。

## 物理

`MmdAnimator` 的 `Simulate Physics` 默认开启，只有模型包含刚体时才会运行喵。物理以固定 60 Hz 使用 Bullet 2.75 模拟刚体与 type 0 关节，并通过 `Pose Cache (MiB)` 与 `Precompute (s)` 预计算 Timeline 片段，拖动时间轴时不会阻塞交互喵。当前不支持 Soft Body、非 type 0 关节与跨角色碰撞；跨模型的骨骼联动可调用 `MmdAnimator.SetExternalParentDelta` 喵。

## 目录结构

```
Assets/MMD/
  Runtime/
    Animation/   MmdAnimator、MmdSkinnedMeshRenderer、骨骼求解、蒙皮与物理桥接
    Assets/      PmxAsset / VmdAsset 等导入资产定义
    Naming/      CP932 表与名称编解码
    Rendering/   URP 着色器、RenderFeatures、内置 Toon 贴图
  Editor/
    Importers/   PMX / VMD ScriptedImporter
    Inspectors/  资产、组件与 Shader 面板
    Readers/     PMX / VMD 解析与校验
    Naming/      OpenCC 名称转译表
  Plugins/
    MmdBullet.bundle/   macOS 原生物理库
    x86_64/             Windows x64 原生物理库
    Native~/            Bullet 2.75 桥接源码与 CMake 构建脚本（Unity 不导入 ~ 目录）
```

## 重新构建原生物理库

`Native~` 目录包含 `MmdBullet.cpp`、`BulletWorld.h`、`CMakeLists.txt` 与 `Bundle.plist`，构建需要 CMake 3.24+ 与 C++17 编译器，首次配置会下载 Bullet 2.75 源码喵。

```bash
cmake -S "Assets/MMD/Plugins/Native~" -B Builds/PhysicsBuild -DCMAKE_BUILD_TYPE=Release
cmake --build Builds/PhysicsBuild --config Release
```

- macOS 产物为 `MmdBullet.bundle`，放到 `Assets/MMD/Plugins/MmdBullet.bundle` 喵
- Windows 产物为 `MmdBullet.dll`，放到 `Assets/MMD/Plugins/x86_64/` 喵
- 托管侧会校验 `mmd_abi()` 返回 `27501`，ABI 不匹配时抛出 `Incompatible MmdBullet plug-in` 喵

## 当前限制

- VMD 的相机、灯光、阴影轨道不播放；PMX Soft Body 与非 type 0 关节未实现喵
- 物理仅支持同角色内的刚体与关节，不支持跨模型碰撞喵
- 未提供原生物理库的平台无法模拟物理，其余功能不受影响喵

## 第三方许可

- Bullet 2.75：`Assets/MMD/Plugins/Bullet-LICENSE.txt`
- Toon 贴图来自 babylon-mmd：`Assets/MMD/Runtime/Rendering/Textures/Toons/babylon-mmd-LICENSE.txt`
- 名称转译使用的 OpenCC 数据：`Assets/MMD/Editor/Naming/OpenCC/LICENSE.txt` 与 `NOTICE.txt`
