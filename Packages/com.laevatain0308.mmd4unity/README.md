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

直接打开本仓库时，Unity 使用 `Packages/com.laevatain0308.mmd4unity` 下的嵌入包，无需重复安装。从旧版迁移前先备份项目，移除旧版本再安装，避免重复 GUID 和原生库冲突。更换已加载的原生库后重启编辑器喵。

详见[使用说明](Documentation~/index.md)、[性能记录](Documentation~/Performance.md)、[原生构建说明](Native~/README.md)和[第三方许可](Third%20Party%20Notices.md)喵。
