# Jolt 5.3.0 与 Bullet 2.75 物理后端试验

**暂定优先验证 Bullet 2.75 的兼容性，保留 Jolt 候选，暂不切换项目默认后端喵。** Jolt 在本机单步更快，在 Aqu3ra 长测出现静止后仍高速摆动的现象喵。缺少原版 MMD 输出及 Windows 实机结果，不能判断原版一致性或宣称全面胜出喵。

## 同条件边界

- Apple M5、macOS ARM64、Unity 6000.6.9f1、Release 单精度、单线程，使用同一原生动态库中的两个实现喵。固定 60 Hz，重力 Y 为 −98 PMX 单位/秒²，禁止休眠，无地面、其他角色或场景碰撞喵。两者速度迭代均为 10，Jolt 另有 2 次位置迭代，迭代算法不同喵。
- Timeline 单片段、速度 1，从第 0 秒连续取到 20 秒，按固定步长得到 1201 个物理前姿态，首姿态静置 60 步再计时喵。每组四次重建世界交错运行，先 Bullet、再 Jolt，下一轮交换顺序喵。单步数据包含写入运动学目标、模拟、读取全部刚体及 Python ctypes 边界，排除 Timeline 采样、渲染和磁盘读写喵。每组每后端共 4800 步计时，四轮同后端所有输出逐字节相同喵。
- 用相同 PMX 刚体、尺寸、质量、姿态、原始双向碰撞掩码和关节坐标系喵。阻尼裁到 [0,1]，将 Bullet 的指数衰减换成相同步长的 Jolt 线性阻尼系数喵。YYB 为 314 刚体、379 关节，Aqu3ra 为 405 刚体、672 关节，扣除两端均由动画驱动的 10 和 9 个关节后，实际分别创建 369 和 663 个动态相关约束喵。
- 两套模型的关节均为类型 0，均无 Soft Body 喵。Bullet 使用 btGeneric6DofSpringConstraint，Jolt 使用 SixDOF、Pyramid 非对称摆动限位和独立位置电机喵。Bullet 2.75 的相对旋转分解采用转置矩阵，Jolt 的角度区间取反交换上下限，Aqu3ra 有 120 个三轴均锁在 1° 的关节，使用第二关节框架偏移喵。两者惯量、材质组合、碰撞裕量、角度分解、弹簧和接触求解仍有差异喵。
- 模式 0 由动画驱动，模式 1 回写位置和旋转，模式 2 仅回写旋转并保留骨骼局部位移喵。无骨骼的刚体仍参与物理，不回写 Transform 喵。未实现 PMM 外部物理交互、冲量 Morph、模式 2 的额外刚体位置反馈或跨模型碰撞喵。

## macOS 实测

每格数值按 **Bullet / Jolt** 排列喵。关节越界在统一的 Bullet 2.75 关节坐标系中逐轴扣除允许区间，再计算三轴向量长度和全帧全关节 P95，偏向衡量 PMX 约束还原程度喵。角越界不是两套姿态之间的四元数夹角喵。

| 模型和动作 | 单步中位数 ms | 单步 P95 ms | 移动越界 P95 | 角越界 P95 ° | 静止速度 P95 |
|---|---:|---:|---:|---:|---:|
| YYB Aipai | 0.974 / 0.397 | 1.071 / 0.425 | 0.177 / 0.133 | 11.31 / 12.24 | 0.272 / 0.600 |
| YYB Vivideba | 0.934 / 0.390 | 1.034 / 0.415 | 0.144 / 0.100 | 9.70 / 10.21 | 0.501 / 0.236 |
| Aqu3ra Aipai | 1.385 / 0.745 | 1.662 / 0.900 | 0.097 / 0.100 | 11.64 / 22.72 | 0.237 / 214.258 |
| Aqu3ra Vivideba | 1.373 / 0.803 | 1.622 / 0.910 | 0.071 / 0.050 | 10.48 / 10.94 | 0.212 / 68.006 |

- 长测连续正放和倒序输入各 20 秒，往返三次，全程不重置物理世界，再保持首姿态 10 秒，统计末两秒动态刚体速度 P95，单位为模型单位/秒喵。这里的倒序输入用于压力测试，Timeline 回退则使用已求值的缓存喵。所有轨迹均为有限值喵。Aqu3ra 的 Jolt 结果仍明显失稳喵。
- Jolt 单因素排查覆盖关闭约束热启动、位置迭代 6 次、120 Hz 插值输入、速度迭代 20 次、Baumgarte 0.05 和关闭关节电机喵。仅关闭约束热启动时 Aqu3ra 两组静止速度降到 0.085 和 0.076，但 YYB 两组静止移动越界 P95 变为 1.806 和 1.683，基线为 0.069 和 0.059 喵。未找到兼顾两套样本的通用参数，不能将这一现象外推到所有 Jolt 应用喵。
- 画面对比中 Aqu3ra Aipai 19.867 秒的发尾卷曲与裙褶、YYB Aipai 19.4 秒的双马尾展开范围明显不同喵。两后端动态刚体位置距离 P95 按表中顺序为 3.272、2.393、2.117、0.906 模型单位喵。
- 保守穿透指标只统计进入可碰撞的动画刚体内部超过 0.0001 的动态刚体中心，按帧去重喵。四组每帧平均个数依次为 0.389 / 0.005、0.166 / 0.054、3.451 / 0.328、2.684 / 0.318 喵。Jolt 的次数较少，但 Aqu3ra Aipai 最深一次为 0.791、Bullet 为 0.199 喵。该指标不覆盖表面相交、动态刚体之间的穿透或最终网格穿模喵。

## Unity 与 Timeline

MmdAnimator.PhysicsStage 为可选运行时接口，未指定时保持原有行为喵。求解器在物理前后两个 Pass 之间提供模型空间骨骼表，按父先子后换回局部姿态，最后一次性提交 Transform 喵。

测试适配器在 AgentScripts 下，仅用于不可变的 20 秒试验片段喵。Live 从预采样的动画目标实时调用动态库，固定步长推进到已求值区间的末端，回跳只读已算帧，非整步时间用位置插值和四元数 Slerp 喵。停止释放原生世界并恢复原始骨骼位置、旋转喵。Unity 和独立进程中同一平台的全量输出逐字节一致，0 → 10 → 3 → 8.007 → 10 秒重复点的所有骨骼矩阵一致喵。

首帧预热和动画输入准备完成后，首次从 0 跳到 10 秒的同步补算耗时为 Bullet 551–845 ms，Jolt 237–488 ms，命中缓存的后三次跳转合计 0.42–0.56 ms 喵。输出缓存约 10.1 / 13.0 MiB，另有等量输入和原生世界开销喵。正式接入仍需后台预计算、缓存预算、片段编辑和重导失效策略喵。当前没有自动挂载后端，也没有给普通角色新增播放时钟喵。

## 复测

在本地工程根目录执行，测试依赖 Unity CLI、Python 3 与 NumPy，源码构建另需 CMake 3.24 以上及 C++17 编译器喵。CMake 从 [Bullet 2.75 归档](https://storage.googleapis.com/google-code-archive-downloads/v2/code.google.com/bullet/bullet-2.75.zip) 和 [Jolt 5.3.0](https://github.com/jrouwe/JoltPhysics/tree/v5.3.0) 下载并校验固定源码喵。只加载本机构建的可信动态库和自己导出的输入喵。

```sh
cmake -S AgentScripts/Physics -B Builds/PhysicsBuild -DCMAKE_BUILD_TYPE=Release
cmake --build Builds/PhysicsBuild --config Release --parallel 6
unity command script run --file AgentScripts/Tests/MmdPhysicsTrial.cs --entry MMD.Tests.MmdPhysicsTrial.Export --timeout 180
```

将生成的动态库复制到 Temp/MmdPhysics 目录，macOS 文件名为 libMmdTrial.dylib，Windows x64 文件名为 libMmdTrial.dll，Visual Studio 生成的 MmdTrial.dll 需重命名喵。以下命令在 Windows 上将 dylib 文件名替换为 dll 文件名喵。

```sh
python3 -B AgentScripts/Physics/trial.py Temp/MmdPhysics/libMmdTrial.dylib
python3 -B AgentScripts/Physics/metrics.py
python3 -B AgentScripts/Physics/overlap.py
python3 -B AgentScripts/Physics/stability.py Temp/MmdPhysics/libMmdTrial.dylib
python3 -B AgentScripts/Physics/stability.py Temp/MmdPhysics/libMmdTrial.dylib 2 3 4 5 6 7
unity command script run --file AgentScripts/Tests/MmdPhysicsTrial.cs --entry MMD.Tests.MmdPhysicsTrial.Live --timeout 180
unity command script run --file AgentScripts/Tests/MmdPhysicsTrial.cs --entry MMD.Tests.MmdPhysicsTrial.Replay --timeout 180
python3 -B AgentScripts/Physics/gallery.py
```

本机已用 Apple Clang 构建 ARM64 dylib、Zig 0.14.1 交叉构建 Windows x64 PE DLL，修正旧 Bullet 在 LLP64 下的指针截断，并在 Jolt 使用带堆回退的临时分配器，解决首次大规模接触缓存分配时的中止喵。Windows 已验证构建、架构及导出符号，尚未在 Windows Unity、IL2CPP 或 Intel Mac 执行喵。

原版验收仍需同版本模型动作、固定帧率和相同初始化条件下的 MikuMikuDance 最终物理骨骼轨迹，需对齐初始静置、地面、重力和采样时刻喵。普通 VMD 只提供输入，不能充当该基准喵。原始模型、动作、截图、轨迹和二进制均保留在本地，未作为项目素材提交喵。
