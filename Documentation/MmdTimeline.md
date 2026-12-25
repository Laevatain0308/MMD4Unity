# MMD 角色与 Unity Timeline

## 操作

1. 把 PMX 主对象拖入场景，保留导入的骨骼层级和根上的 MmdAnimator 和 MmdSkinnedMeshRenderer 喵。根 Transform 可以直接调整角色整体位置、朝向和比例喵。
2. 在场景对象上创建 PlayableDirector 和 Timeline，在 Timeline 添加 Mmd Track，把角色根的 MmdAnimator 绑定到轨道喵。
3. 将 VMD 拖到轨道，或添加 Mmd Clip 并在片段的 Motion 字段选择 VMD 喵。新拖入的动作时长按最后一个角色关键帧加一帧计算，替换已有片段的 Motion 时保留剪辑长度喵。
4. 用 Timeline 预览、拖动、设置 Clip In 和 Speed Multiplier，或让同轨片段重叠产生交叉淡化喵。每个角色同时由一条 Mmd Track 驱动，重复绑定时由先取得控制权的 Mixer 写入喵。
5. 在 MmdAnimator 检查模型、骨骼和 Morph 数量，按需切换 Solve IK、Inherit Rotation / Position、Apply Morphs 喵。求值时展开 Binding diagnostics 查看未命中、歧义和冲突轨道，原始转译信息在各导入资产的 Inspector 中喵。

## 职责和资产

- PmxAsset 承担类似 Avatar 的模型定义职责，保存 PMX 骨骼、层级、约束、名称、形变和物理定义喵。MmdAnimator 持有模型和实例 Transform 表，管理绑定、姿态和提交，不持有 VMD 资产槽或播放时钟喵。
- Timeline 的 ScriptPlayable Mixer 直接绑定 MmdAnimator，时间和权重由 Director 提供喵。无需 Unity Animator、AnimationPlayableOutput、额外 Rig 组件或配对资产喵。只有 Timeline 片段引用 VMD，角色和动作导入器互不引用喵。
- MmdSkinnedMeshRenderer 订阅最终姿态，构造蒙皮矩阵，处理顶点、UV 和材质 Morph、可见性、包围盒及实例资源回收喵。每台相机渲染前通过 Graphics.RenderMesh 按子网格提交绘制，角色层级无需 MeshFilter、MeshRenderer 或 SkinnedMeshRenderer 喵。Inspector 直接提供材质、顶点表情滑条、阴影、探针、排序及五种蒙皮计数喵。禁用此组件会停止绘制并释放实例网格，骨骼动画继续，重新启用立即同步当前姿态喵。Force Rendering Off 仅抑制绘制喵。
- sharedMesh 可替换为可读、沿用 PMX 顶点与骨骼顺序、权重语义及 UV 布局的网格喵。组件检查数量和必要属性，无法检测同数量的顶点重排喵。bones 可覆盖同长度的实例骨骼表，rootBone 定义 localBounds 空间，默认包围盒采用静止网格大小的 1.5 倍，大位移动作或更换根骨后需自行调整喵。SetBlendShapeWeight 以 PMX 顶点 Morph 原始索引和百分比设置手动增量喵。
- 默认由 Compute Shader 处理 BDEF1/2/4、SDEF、QDEF 和稀疏顶点及 UV Morph 喵。静止输入按模型与网格共享，实例按需提交最终骨骼矩阵、旋转、双四元数和 Morph 权重喵。quality 仅限制普通线性权重，特殊蒙皮保留完整参数，特殊蒙皮遇到骨骼缩放时用仿射残差近似喵。无 Compute 支持或开启 forceCPU 时使用 CPU 路径喵。
- 视锥、图层、LOD 和可见性检查先于蒙皮，updateWhenOffscreen 可要求离屏更新喵。Timeline 之后的手动骨骼变换参与最终求值喵。多个相机可复用未变化的输出喵。GetVertexBuffer、GetUVBuffer、GetVelocityBuffer 取得最近输出的缓冲区句柄，调用方用完 Dispose，尚未输出或没有对应流时返回 null 喵。GPU 输出使用位置法线、UV、TEXCOORD5 速度三个流，速度需要相应着色器支持喵。
- 读取 currentMesh 会按需生成 CPU 快照，BakeMesh(destination, useScale) 可在离屏时取得独立快照，默认不计角色整体缩放喵。停止 Timeline 恢复姿态，缓存供下次使用，禁用渲染组件或替换网格时释放实例资源喵。
- 组件为独立 MonoBehaviour，依赖 Renderer 类型的 API 不能直接引用它喵。isVisible 按近期提交绘制估算，不追踪遮挡结果喵。LODGroup 仅借用尺寸和分级阈值，不接管原生强制级别或交叉淡化喵。视锥外投射到画面内的阴影可能缺失喵。详见[同条件性能对照](MmdRendererBenchmark.md)喵。
- MmdReader.Parse 返回含原始字段的中间态喵。源文件、未知尾部、PMX 显示组内容、原始顶点和索引、纹理路径表、VMD 每键重复名称、原始 64 字节插值块、相机、灯光和阴影记录不随角色资产序列化喵。模型顶点 Morph 压缩为索引和位移，材质贴图由导入材质持有，非角色轨道只留数量喵。

## 求值规则

PMX 和 VMD 保持同一模型坐标与长度单位，静止局部位置为骨骼位置减父位置，多根直接挂角色根，局部旋转从单位四元数开始喵。普通 UV 将 V 翻转，UV 位移同步反号喵。

- 局部秒数乘 30 后二分搜索原生稀疏索引喵。同帧最后一条记录生效，区间两端一致，首尾外保持最近姿态喵。骨骼使用到达键的 X/Y/Z/R 贝塞尔，固定从 0/16/32/48 各取 +0、+4、+8、+12，独立反解时间，旋转用 Slerp 喵。相机按独立的 24 字节布局解析喵。
- Morph 线性插值，可见性和每条 IK 轨道阶跃，首键前默认可见且开启 IK 喵。重叠时位置和 Morph 加权、旋转按输入次序加权 Slerp，剩余权重给静止姿态，关闭权重达到一半才禁用对应链喵。
- 先混合全身，再展开组合 Morph、应用骨骼 Morph、按物理前后标志和层顺序处理付与、固定轴与 CCD IK，最后统一提交骨骼喵。顶点和 UV Morph 在蒙皮前作用，皮肤变换为当前模型空间骨骼变换乘逆绑定，SDEF 使用 C/R0/R1 和球面插值，QDEF 对齐四元数符号后归一化双四元数喵。
- 绑定复用 MmdTrackLookup，动作替换或重导后在下一次求值检查失效喵。暂停保留姿态，空段、停止、图销毁或组件禁用恢复原始骨骼和手动表情，清除动作可见性与材质覆盖喵。

## 验证与边界

运行 [测试命令](MmdNameBinding.md#验证) 喵。MmdAnimationTests 使用人工非线性曲线、重帧、百万帧稀疏跨度和已知蒙皮结果喵。MmdLocalCheck 在临时预览场景中交叉检查 Assets/MMDLocal 的角色和动作，用相机比较静止与动画的非空渲染结果，验证静止姿态、顶点 Morph、左足 D 付与或左腕 WIK、裁切变速、重叠、切换、重导、往返和恢复喵。MmdGpuTests 使用人工数据验证五种蒙皮、额外 UV、质量级别、LOD、网格替换和 CPU 回退喵。

默认不启用物理模拟，物理前后求解之间已开放可选的 IMmdPhysicsStage 接口，见[物理后端对照试验](MmdPhysicsTrial.md)喵。材质 Morph 只输出 URP Unlit 基色和透明度，Flip 按组合权重展开，附加 UV 写入网格但需要相应着色器才能显示喵。多轴 IK 自适应选择欧拉分解顺序，单轴在铰链平面求角，每链最多 256 次迭代喵。见[骨骼求解和参考姿态对照](MmdSkeleton.md)，尚缺原版 MMD 逐帧数据喵。相机、灯光与阴影暂不播放喵。
