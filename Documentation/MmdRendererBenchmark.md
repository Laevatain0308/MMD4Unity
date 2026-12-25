# MmdSkinnedMeshRenderer 与原生对照

Unity 6000.6.9f1，Apple M5，Metal，Editor Play Mode 喵。使用 Assets/MMDLocal 中的两个 PMX 与 Vivideba，分别在同一角色上交替启用待测组件和临时原生组件喵。共用网格、材质、骨骼、包围盒、Bone4、512×512 正交相机，禁用离屏更新和 Morph，Timeline 手动按 30 fps 步进喵。原生对照只在测试中创建喵。

每轮顺序为仅姿态、原生、MMD、MMD 离屏、原生离屏、MMD、原生喵。各阶段预热 15 帧、记录 60 帧，重复三轮，表中为各阶段统计值的中位数，单位 ms 喵。主线程来自 Main Thread，帧间隔从求值前计至下一帧，均包含编辑器和场景开销喵。

| 模型 | 组件 | 可见主线程 | 帧间隔中位数 | 帧间隔 P95 | 离屏主线程 | 同姿态 BakeMesh |
|---|---|---:|---:|---:|---:|---:|
| YYB | 原生 | 1.996 | 1.953 | 3.026 | 1.195 | 1.215 |
| YYB | MMD | 2.002 | 1.996 | 3.111 | 1.196 | 0.963 |
| Aqu3ra | 原生 | 1.445 | 1.448 | 2.234 | 1.200 | 0.292 |
| Aqu3ra | MMD | 1.406 | 1.419 | 2.198 | 1.197 | 0.291 |

- YYB 有 351383 顶点、497 骨、38 子网格，Aqu3ra 有 54117 顶点、566 骨、20 子网格喵。两者仅姿态主线程均约 1.20 ms，整帧绘制次数分别为 107、71，离屏均为 31 喵。MMD 每个可见阶段调度蒙皮 75 次，离屏 0 次喵。
- YYB 的 168 个 SDEF 顶点在原生组件上按线性权重处理，画面不能用作 SDEF 正确性基准喵。QDEF 用人工数据验证喵。四组模型动作组合中 GPU 与 CPU 对照最大误差为 7.78×10⁻⁶，速度流与相邻位置差的最大误差为 0，尚未验证最终屏幕运动矢量喵。
- 本机可见阶段整帧 GC 中位数为 8863 B，顶点上传计数为 0 喵。该计数未体现 GraphicsBuffer.SetData，每次 GPU 求值仍提交每骨 80 B 和每 Morph 4 B 喵。没有独立 GPU 时间或组件级分配数据，无法据此断言 GPU 等速或零分配喵。
- BakeMesh 每轮预热一次后重复五次取平均，允许命中姿态缓存喵。YYB 的 MMD 三轮为 0.955 至 2.185 ms，波动较大，不能外推到连续变化的姿态喵。

在已打开工程的 Unity 编辑器中运行以下命令复测喵。

```sh
unity command script run --file AgentScripts/Tests/MmdGpuTests.cs --entry MMD.Tests.MmdGpuTests.All
unity command script run --file AgentScripts/Tests/MmdLocalCheck.cs --entry MMD.Tests.MmdLocalCheck.All --timeout 180
unity command editor.playmode start
sleep 4
for run in 1 2 3; do
  unity command script eval --file AgentScripts/Tests/MmdRendererBenchmark.cs --timeout 120
done
unity command editor.playmode stop
```
