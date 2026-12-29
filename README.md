# MMD4Unity

在 Unity 中直接导入 PMX 模型与 VMD 动作、用 Timeline 驱动的 MMD 插件喵。插件自带骨骼求解（FK、付与、IK、Morph）、GPU/CPU 蒙皮、URP 着色器与 Bullet 2.75 物理，不依赖 Unity Animator、SkinnedMeshRenderer 或配对资产喵。

## 环境要求

- Unity 6000.6（当前验证版本 `6000.6.9f1`），Universal Render Pipeline 17.6 与 Timeline 6.6 喵
- 包内提供 macOS Universal（Apple Silicon / Intel）和 Windows x64 的 Bullet 原生库，安装后无需编译，也无需安装 Git LFS 喵。

## 通过 Unity Package Manager 安装

在 **Window → Package Management → Package Manager** 中选择 **+ → Install package from git URL**，粘贴以下地址喵。

```text
https://github.com/Laevatain0308/MMD4Unity.git?path=/Packages/com.laevatain0308.mmd4unity
```

Unity 会自动解析 Timeline 和 URP 依赖。请使用 URP 工程，确保本机 Git 可用。需要固定版本时在 URL 末尾追加 `#提交哈希` 喵。

直接打开本仓库时，Unity 使用 `Packages/com.laevatain0308.mmd4unity` 下的嵌入包，无需重复安装。从旧版迁移前先备份项目，移除旧的 `Assets/MMD` 副本再安装，避免重复 GUID 和原生库冲突。更换已加载的原生库后重启编辑器喵。

## 快速开始

1. **导入 PMX**：把 `.pmx` 拖入 Project 窗口，位于 Assets 内、按相对路径引用的贴图会自动解析喵。导入器可选 Shader Preset（Classic / Stylized Toon / Lit / Unlit）、自定义 Shader 以及是否计算切线喵。
2. **放置角色**：把生成的主对象拖进场景，根节点上已有骨骼层级、`MmdCharacterAnimator` 与 `MmdSkinnedMeshRenderer` 喵。根 Transform 可直接调整整体位置、朝向和缩放喵。
3. **导入 VMD 与 Timeline**：把 `.vmd` 拖入工程，然后在场景中创建 `PlayableDirector` 与 Timeline，添加 **Mmd Character Track** 并把角色的 `MmdCharacterAnimator` 绑定到轨道，再把 VMD 拖到轨道或添加 **Mmd Clip** 并在 Motion 字段选择 VMD 喵。支持 Clip In、Speed Multiplier 以及同轨片段重叠的交叉淡化喵。
4. **调整求值**：在 `MmdCharacterAnimator` Inspector 中按需开关 `Solve IK`、`Inherit Rotation / Position`、`Apply Morphs` 和 `Simulate Physics`，并查看 Timeline 绑定诊断喵。
5. **渲染**：默认按 URP + Compute Shader 走 GPU 蒙皮（BDEF1/2/4、SDEF、QDEF，支持顶点、UV 与材质 Morph），无 Compute 支持时或开启 `Force CPU` 后走 CPU 路径喵。
6. **URP Renderer Feature**：按需在 URP Renderer Data 中添加 `MmdOutlineRendererFeature`（单独批量绘制描边 pass，避免打断 SRP Batcher）和 `MmdDepthNormalsRendererFeature`（提前请求 Depth / DepthNormals 预通道）喵。

## 相机动画

1. 把相机 `.vmd` 导入 Project，动画与角色动作共用 `VmdAsset` 和 `MmdClip` 喵。
2. 在 Hierarchy 右键选择 **MMD → Camera**，或把 `Packages/com.laevatain0308.mmd4unity/Runtime/Prefabs/MMD Camera.prefab` 拖入场景喵。预制体带有已启用的 URP 相机，不添加 Audio Listener，也不会关闭已有相机喵。多相机场景请检查渲染优先级喵。
3. 在 Timeline 添加 **Mmd Camera Track**，把相机根节点的 `MmdCameraAnimator` 绑定到轨道，将相机 VMD 拖到轨道上喵。播放、暂停、拖动、裁剪、变速和片段混合均由 Timeline 控制喵。停止或进入空隙时恢复原始相机姿态和投影喵。
4. 角色与相机使用同一舞台原点，可挂在同一个父节点下整体移动喵。用根节点调整整套镜头的摆放和统一缩放，用 Target Offset、Distance Scale 和 Fov Scale 微调构图喵。Output 指向子相机，动画在其父节点的局部空间求值，不自动跟随角色骨骼喵。

相机以 30 fps 为时间基准，使用后一关键帧的六条 Bézier 曲线，保留欧拉角长旋转和有符号距离喵。相邻一帧的关键帧在子帧保持前一镜头，直到下一帧硬切喵。正交模式用旋转中心处透视视锥的半高近似正交尺寸喵。

升级时已有场景和轨道通过原脚本 GUID 延续引用喵。自定义 C# 脚本请把 `MmdAnimator` 和 `MmdTrack` 分别改为 `MmdCharacterAnimator` 和 `MmdCharacterTrack` 喵。

## 导入面板说明

- **PMX**：Inspector 分为 Model / Rig / Materials 三个页签，Materials 页签支持 `Extract Materials...` 与材质重映射，Rig 页签显示骨骼、Morph 与物理统计，底部可展开原始数据与导入诊断喵。
- **命名转译**：导入时会自动把中文与日文骨骼、Morph 和轨道名转译为可用的日文名（OpenCC 简→繁→日），不需要配对文件，转译结果与歧义记录可在资产的 Inspector 中查看喵。
- **VMD**：默认按 CP932 解码，非标准文件可在 Inspector 选择 UTF-8、GBK、CP949 或 Big5 后 Apply；`Full Ik Names` 可切换 IK 名称比较方式喵。
- **材质**：四种 MMD Shader 均由 `MmdShaderGUI` 提供统一面板，可设置表面模式、Toon/Sphere 贴图、Rim 与描边参数喵。
- **MmdSkinnedMeshRenderer**：Inspector 提供网格替换、材质、BlendShapes 滑条、阴影/探针/排序、LOD 与五种蒙皮（BDEF1/2/4、SDEF、QDEF）统计，以及 GPU/CPU 切换、离屏更新等选项喵。

## 物理

开启 `Simulate Physics` 后，未在 Timeline 影响期间（未绑定 VMD、Timeline 停止或处于片段空隙）始终运行实时物理模拟，可在 Scene 视图或运行时移动、旋转角色根节点和任意骨骼喵。对普通骨骼的操作通过骨架、约束和碰撞传递，实际响应取决于 PMX 的刚体和关节配置喵。

在 Timeline 接管角色期间，可通过 `Mode` 在两种模拟模式间切换喵：

- **Realtime**（默认）：物理世界按现实时间持续运行，不建立或读写缓存；Timeline 暂停时保持当前动画姿态并继续模拟，恢复播放时自然延续原有惯性，倒放时骨骼倒放、物理正向推进；发生不连续跳转或循环回绕时按目标时刻重新初始化并执行短回溯预热（快速连续拖动时延迟至停顿后预热）喵。默认开启 `Auto Sleep`（`physicsSleep`），当静置或暂停的实时物理在连续时间窗内收敛至仅有高频接触微抖动时自动休眠（可通过 `PhysicsSleeping` 查询），移动根节点、编辑任意骨骼、切换求解选项或输入新动画时立即唤醒；需要保留极微弱持续运动时可关闭该选项（不影响 Cached 模式）喵。
- **Cached**：完全服从 Timeline 时间，播放头与后台模拟头解耦，已计算的物理历史不会因向前播放而丢弃；通过 `Pose Cache (MiB)` 管理内存工作集（LRU），通过 `Disk Cache` 在 `Library/MMD/PhysicsCache/` 按 2 秒分块持久化历史帧（按刚体 Mode 仅保存 Mode 1 的位置/旋转与 Mode 2 的旋转）并在每个完整分块落盘时同步保存带 CRC32 校验的物理检查点（`ckpt_XXXX.bin`），重载缓存越界或局部失效续算时直接从最近检查点逐比特精确恢复，无需从第 0 帧重算；开启 `Background Precompute` 时以低优先级在后台继续预计算剩余片段；开启 `Seek Preview` 时，冷跳转到距已缓存区间超过 1 秒且拖动停顿后的时刻，会在后台一次性计算 0.5 秒短回溯临时预览姿态（不写入标准缓存），待标准缓存就绪后无缝替换；编辑片段或淡入淡出曲线时自动执行局部缓存失效，保留变化时刻之前的有效历史与检查点；Inspector 提供进度条、`Bake Physics` 全速预计算与 `Clear Cache / Clear All Disk Cache` 清理功能；暂停时物理完全冻结（手动调整普通骨骼仍可正常形变网格，不触发动态刚体重算，也不污染缓存），恢复播放或重新求值时回到对应缓存姿态喵。

### 物理调度与离线求值

- 实时跳转会先显示目标动画姿态，再由独立的 Bullet 世界完成 15 步预热喵。新跳转会淘汰过时任务，主线程接管最终世界并沿用已有速度和接触状态喵。
- `PhysicsPending` 同时覆盖实时预热、拖动停顿等待和缓存模式下的精确姿态请求喵。离线逐帧导出时，在 `PlayableDirector.Evaluate()` 后调用 `CompletePhysics()` 并检查返回值，交互预览可等待自动更新喵。
- 原生 Bullet 2.75 已按多世界线程安全修补（开启 `BT_NO_PROFILE`、隔离全部全局计数）并移除全局互斥锁，独立角色世界可真并行推进；托管调度器让实时模拟与播放头请求无阻塞进入，同时把后台烘焙与预计算限制在受控并发池（`clamp(CPU/2, 1, 4)`）内为主线程留出核心，相同缓存路径的角色共享后台烘焙及预计算喵。
- 停止或重建会话后，旧会话在后台补写尾块并释放资源，读取同一缓存的后续任务自动等待前序提交喵。工具在删除临时缓存目录前先停止相关角色，再调用 `await MmdCharacterAnimator.PendingPhysicsCleanup()` 等待已提交的清理任务喵。

其他说明喵：

- 手动调用 `PlayableDirector.Evaluate()` 且没有有效帧时长时，实时模式把正反向不超过 1/30 秒的步进视为连续播放，更大的步进按跳转处理喵。同一时刻重复求值会保留手动编辑，替换动作导致采样姿态变化时会更新输入喵。
- 缓存模式优先读取并校验播放头所在的分块，跨分块插值会检查两边的数据喵。Inspector 的 `Persisted` 和 `PhysicsDiskCacheProgress` 表示从区间起点连续校验通过的落盘进度，跳转可能在前面的分块校验结束前就显示准确姿态喵。写入失败时会停止烘焙和后台预计算，当前会话继续在内存中解算，原因见 `PhysicsDiskCacheError` 喵。排除存储问题后调用 `InvalidatePhysics()` 可重新建立会话喵。
- 每个分块包含 120 帧，完整分块和区间末帧立即提交喵。其余帧暂存在内存，停止追加约 300 ms 后合并写入，停止或重建会话时补写，清理时丢弃喵。`CompletePhysics()` 等待当前姿态就绪，`PhysicsDiskCacheBusy` 表示磁盘缓存会话还有后台工作或待写数据喵。
- `Pose Cache (MiB)` 控制 L1 姿态缓存，`Chunk buffers` 和 `PhysicsChunkBufferBytes` 单独统计当前会话按需借用的分块数组喵。会话结束后按大小复用，进程内空闲池最多保留 16 个数组、共 8 MiB，不计入单个角色的 L1 预算喵。
- 磁盘缓存只读取当前格式，使用 CRC32 校验数据喵。扫描、校验和沿用未改动区间的缓存都在后台执行，Inspector 的磁盘占用统计有短暂延迟喵。
- 直接拖动动态骨骼时（实时物理下），关联刚体临时跟随输入，约 150 ms 没有新输入后交回模拟喵。切换刚体模式会按当前刚体姿态重建实时世界，速度和接触历史会重置喵。
- 编辑模式下空闲与暂停期间的实时结果直接提供给蒙皮，避免自动把物理输出写入场景骨骼；运行模式下会回写骨骼 Transform 喵。建议角色根节点使用正的等比缩放喵。
- `MmdCharacterAnimator` 的 `Simulate Physics` 默认开启，只有模型包含刚体时才会运行，以固定 60 Hz 使用 Bullet 2.75 模拟刚体与 type 0 关节喵。当前不支持 Soft Body、非 type 0 关节与跨角色碰撞；跨模型的骨骼联动可调用 `MmdCharacterAnimator.SetExternalParentDelta` 喵。

## 目录结构

```
Packages/com.laevatain0308.mmd4unity/
  package.json
  Runtime/
    Animation/
      Camera/      MmdCameraAnimator
      Character/   MmdCharacterAnimator、姿态、骨骼与轨道匹配
      Sampling/    VMD 关键帧查找、补间和相机采样
      Timeline/    角色与相机轨道、共享 Clip 与 Mixer
      Physics/     Bullet 桥接与模拟、缓存
      Skinning/    MmdSkinnedMeshRenderer、CPU / GPU 蒙皮
    Assets/      PmxAsset / VmdAsset 等导入资产定义
    Naming/      CP932 表与名称编解码
    Rendering/   URP 着色器、RenderFeatures、内置 Toon 贴图
    Prefabs/     MMD Camera.prefab
    Plugins/     macOS Universal、Windows x64 原生库与导入设置
  Editor/
    Importers/   PMX / VMD ScriptedImporter
    Inspectors/  资产、组件与 Shader 面板
    Readers/     PMX / VMD 解析与校验
    Naming/      OpenCC 名称转译表
  Tests/
    Editor/       无需外部 PMX、VMD 的 EditMode 回归测试
    Performance~/ 本地角色基准
  Native~/        Bullet 源码引用、补丁、桥接源码和验证脚本
  Documentation~/ 使用说明与性能记录
```

## 维护与测试

- 原生构建、源码下载和修改清单见 [Native~/README.md](Packages/com.laevatain0308.mmd4unity/Native~/README.md)，源码归档的 SHA-256 固定在 CMake 配置中。两端使用 ABI 27502 喵。
- 在仓库工程的 Test Runner 中运行 `MMD.Tests.Editor`。Git 依赖方式需在测试工程启用该包的 `testables`。基准方法和数据见 [性能记录](Packages/com.laevatain0308.mmd4unity/Documentation~/Performance.md) 喵。
- 物理缓存为可重建的派生数据。新版使用独立的 v3 缓存目录，旧版缓存不会被读取喵。

## 当前限制

- VMD 的灯光和阴影轨道尚未支持播放，PMX Soft Body 与非 type 0 关节未实现喵
- 物理仅支持同角色内的刚体与关节，不支持跨模型碰撞喵
- 未提供原生物理库的平台无法模拟物理，其余功能不受影响喵

## 许可证

项目原创部分采用 MIT 许可证。第三方组件保留各自的授权条款喵。

- Bullet 2.75：`Packages/com.laevatain0308.mmd4unity/Runtime/Plugins/Bullet-LICENSE.txt`
- Toon 贴图来自 babylon-mmd：`Packages/com.laevatain0308.mmd4unity/Runtime/Rendering/Textures/Toons/babylon-mmd-LICENSE.txt`
- 名称转译使用的 OpenCC 数据：`Packages/com.laevatain0308.mmd4unity/Editor/Naming/OpenCC/LICENSE.txt` 与 `NOTICE.txt`
