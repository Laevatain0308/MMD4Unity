# 骨骼求解和参考姿态对照

## 求值约定

- Timeline 先混合动作，MmdPose 分开保留动画与骨骼 Morph，MmdSkeleton 在每次求值重新初始化关节，不跨帧延用 IK 修正喵。
- FK 使用 PMX 静止位置差和局部偏移，按需迭代更新父链，所有计算结束才提交 Transform 喵。骨骼处理顺序为物理前后标志、变形层、PMX 索引，当前两个阶段之间没有物理模拟喵。
- 普通 Append 取来源关节当前的局部旋转和位移增量，包含已生效的 Morph、付与和 IK 修正喵。Local Append 取来源当前模型空间旋转及相对静止位置的位移，包含父链影响，参见 [PMX 编辑器作者的说明](https://kkhk22.seesaa.net/article/312703073.html) 喵。旋转权重按单位四元数到来源的最短弧进行轴角缩放，支持负系数与超过 1 的系数喵。
- CCD 在关节父空间计算，第一节角步长受 PMX 角度限制，后续按链序号加一放大，单链最多 256 轮喵。铰链在允许平面中求有符号角，完全伸直且目标在内侧的两节链会尝试一个允许方向的小弯曲喵。多轴限位根据可用的中间轴选择 YXZ、ZYX 或 XZY 分解，极端奇异点和多条链修改同一关节仍需原版对照喵。
- 外部亲骨骼通过 MmdAnimator.SetExternalParentDelta(key, delta) 设置模型空间下相对绑定姿态的刚体变换，下次求值生效，ClearExternalParentDelta(key) 清除喵。映射由调用者管理，不读取 PMM 或自动关联其他角色喵。

## 已运行的验证

MmdSkeletonTests 使用 24 骨人工骨架，检查已知 FK、普通和 Local 付与、负权和外推、多级跨阶段付与、骨骼 Morph、固定轴、外部亲、135° 铰链、直腿回弯、多轴限位、单步角限制、单链开关、跳转和停止恢复喵。

独立求解使用 babylon-mmd 1.3.0 的 MmdRuntimeBone、IkSolver、AppendTransformSolver，共享 Unity 求解前的动作采样、Morph 输入和开关，忽略 Unity 输出的最终变换喵。该对照只验证骨骼求解，不检验 VMD 解析和绑定，不代表原版 MikuMikuDance 的结果喵。

每组在第 0、1、15、30、60、90、150、240、360、600 帧按 PMX 索引比较模型空间位置和四元数最短角，容差分别为 0.001 模型单位和 0.1° 喵。

| 模型 | 动作 | 超差数 / 总数 | 最大位置差 | 最大角差 |
|---|---|---:|---:|---:|
| Aqu3ra | Aipai | 0 / 5660 | 5.40e-6 | 0.000156° |
| Aqu3ra | Vivideba | 0 / 5660 | 3.97e-6 | 0.000073° |
| YYB | Aipai | 0 / 4970 | 7.01e-6 | 0.000128° |
| YYB | Vivideba | 0 / 4970 | 6.70e-6 | 0.000039° |

这两份动作会关闭足和足尖 IK，Aqu3ra 的额外 WIK 仍参与求解，腿部开启状态另用人工测试覆盖喵。首轮 YYB 的负权付与出现 9 个超差点，改用显式四元数幂后全部通过喵。

## 复测

独立求解器仅用于编辑器外的测试，临时依赖和模型数据不加入 Unity 工程资产喵。

```sh
unity command script run --file AgentScripts/Tests/MmdSkeletonTests.cs --entry MMD.Tests.MmdSkeletonTests.All
unity command script run --file AgentScripts/Tests/MmdPoseComparison.cs --entry MMD.Tests.MmdPoseComparison.Export
work=$(mktemp -d)
cp AgentScripts/Tests/MmdBabylonReference.mjs "$work/ref.mjs"
(
  cd "$work" || exit 1
  npm install --ignore-scripts --no-audit --no-fund babylon-mmd@1.3.0 @babylonjs/core@9.40.0 esbuild@0.28.2
  node_modules/.bin/esbuild ref.mjs --bundle --platform=node --outfile=ref.cjs
)
node "$work/ref.cjs" Temp/MmdPoseComparison/*-????????????????????????????????.jsonl
unity command script run --file AgentScripts/Tests/MmdPoseComparison.cs --entry MMD.Tests.MmdPoseComparison.Compare
```

## 原版 MMD 基准

仍缺原版运行结果喵。对照时使用相同 PMX、VMD，禁用物理和外部变换，保持模型根为单位变换，记录原版求解完成后的骨骼模型空间位置与旋转喵。若采集的是蒙皮矩阵，需先去除逆绑定的影响喵。只含控制骨骼关键帧的 VMD 不能代替最终姿态喵。

将参考结果按下面的 JSON Lines 结构放入 Temp/MmdPoseComparison/角色名.original.reference.jsonl，再运行 Compare 喵。首行的两个 GUID 从 Export 输出读取，每帧的两个数组需按 PMX 索引包含所有骨骼，示例仅演示单骨格式喵。Compare 对目录下每份参考文件重新求值，报告来源、最大误差骨骼和帧号，有超差则失败喵。

```jsonl
{"pmx":"PMX_GUID","vmd":"VMD_GUID"}
{"frame":0,"positions":[{"x":0,"y":0,"z":0}],"rotations":[{"x":0,"y":0,"z":0,"w":1}]}
```
