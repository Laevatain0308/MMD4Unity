# PMX 与 VMD 的独立名称转译

老大，直接拖入 PMX 或 VMD 即可完成导入，无需创建配对文件喵。选中资产后，在 Inspector 展开 Bone Names、Morph Names 或 Bone Tracks、Morph Tracks、Ik Tracks 查看结果，Name Diagnostics 记录修复和歧义喵。VMD 的 Encoding 默认为 CP932，非标准文件可单独选择 UTF-8、GBK、CP949、Big5 后 Apply，依赖 Unity Editor 对相关代码页的支持喵。

## 数据与查找

- PmxAsset.boneNames 和 morphNames 与原表一一对齐，原始本地名、英文名和索引仍在各自记录中喵。IK 与控制骨骼共用修复名，只索引带 0x20 标志的骨骼喵。
- VmdAsset 的每条 Track 保存 name、有效字节 sourceHex、按帧号稳定排序的稀疏 indices，重帧保留文件顺序喵。IK 的 indices 和 switchIndices 共同定位 visibility[i].ik[j] 喵。原始记录不重排，只有 MmdReader.Parse 返回的导入中间态可通过 ModelField、BoneField、MorphField、IkField 查看含填充的完整原始字节喵。导入后的资产只在轨道保存一次有效名称字节，不保存源文件副本喵。
- 分组按首个 NUL 前的字节进行，首字节为零时记录到下一个 NUL，拒绝自动匹配喵。独立源轨道若归入相同名称，保留各自记录并将查找名留空，避免静默覆盖喵。已经写成完全相同字节的两条历史轨道无法可靠拆分喵。
- IK 读取固定 20 字节，默认与 Blender mmd_tools 一样取前 15 字节解释，Full Ik Names 可使用完整字段喵。查找时还接受唯一的 16–20 字节原始 IK 名喵。
- 每个模型可缓存一个 MmdTrackLookup，每条轨道只需查找一次，返回原始索引或 -1 喵。

```csharp
var lookup = new MMD.Runtime.Animation.MmdTrackLookup(model);
foreach (var track in motion.boneTracks)
{
    int bone = lookup.Bone(track.name);
    if (bone < 0) continue;
    // track.indices indexes motion.bones in time order.
}
```

## 命名与修复

骨骼、Morph 和 IK 各自按兼容名称做区分大小写的精确查找，未命中时再用 Unicode NFKC（FormKC）比较喵。只有唯一候选才返回索引，折叠后重名会在 PMX 的 Name Diagnostics 中列出候选索引，仍可通过原拼写精确命中喵。调用 `lookup.Morph(name, out var ambiguous)` 时，返回 -1 且候选非空表示歧义，候选为空表示未找到喵。Bone、IK 同理喵。

例如模型同时有 `A1` 和 `Ａ１`，两个名称都能精确命中各自目标，而 `Ａ1` 会报告歧义喵。NFKC 只用于比较，既不改写 PMX 兼容名，也不合并不同原始拼写的 VMD 轨道喵。

仅 Morph 在精确、NFKC 均无候选时再比较日文拼写喵。把常用片假名转成平假名、小写假名转成对应的大写假名，含假名或汉字的名称末尾 L/R 对应左/右，例如 `ウインク2R` 与 `ウィンク２右`、`ジト目` 与 `じと目` 喵。保留数字和字符数量，`にっこり` 与 `にこり` 仍不同喵。任一级出现多候选立即报告歧义，不继续回退喵。这是工程兼容策略，未验证原版 MMD 是否采用同样规则喵。

PMX 按 [mmd_tools 的模型修复操作](https://github.com/MMD-Blender/blender_mmd_tools/blob/b0ba6ae12fcf4e827f679f2a858875f0a0a4905a/mmd_tools/operators/model_validation.py#L460-L658) 的顺序生成派生名喵。合法短名无需字符转换，超长、不可编码、空名或重名才使用 OpenCC 的 STPhrases、STCharacters、JPVariants，过滤不能无损表示的字符，空结果退回 bone 或 morph 喵。按完整字符限制到 CP932 的 15 字节，冲突时从 2 起编号并给数字预留字节喵。按已处理名称判重，先占用短名的对象可能影响后续编号喵。

骨骼取 PMX 原顺序，Morph 依次处理顶点、组合、骨骼、材质和 UV，同类按原顺序，扩展类型放在最后喵。Blender 的实际姿态骨骼顺序可能不同，未模拟用户配置的附加禁用字符替换喵。使用同版本词典的 C# 转换器和严格往返 CP932 表，未证明所有 Unicode、分词和特殊编码都与 Python 一致喵。这里执行的是模型派生名修复，未验证原版 MMD 行为，也不会修补 VMD 已丢失的半字符喵。

词典与许可位于 Assets/MMD/Editor/Naming/OpenCC，PMX 导入器跟踪其源依赖喵。修改转译逻辑时应递增相关 ScriptedImporter 版本，重新生成派生数据喵。

## 验证

```sh
unity command script run --file AgentScripts/Tests/MmdTests.cs --entry MMD.Tests.MmdTests.All
unity command script run --file AgentScripts/Tests/MmdNameTests.cs --entry MMD.Tests.MmdNameTests.All
unity command script run --file AgentScripts/Tests/MmdAnimationTests.cs --entry MMD.Tests.MmdAnimationTests.All
unity command script run --file AgentScripts/Tests/MmdLocalCheck.cs --entry MMD.Tests.MmdLocalCheck.All --timeout 180
```

最后一项需要 Assets/MMDLocal 下的本地样本，逐份重导、卸载读回、核对运行时字段、纹理、网格和特殊蒙皮参数，检查跨格式依赖和稀疏索引覆盖，再交叉执行 [Timeline 验证](MmdTimeline.md)喵。原版对照实验可用 AgentScripts/Generators/GenerateNameProbe.py 生成独立样本，不能将本项目结果当作原版实测喵。
