# 已知坑

## Release 下同一个项目可能加载两个生成器

`VeloxDev.Core.Generator` 在默认 Release 是 `PackageReference`，会随 Core 的 NuGet 包传递到消费方。消费方若同时用无条件、`ReferenceOutputAssembly="false"` 的 `ProjectReference` 引用本地生成器，csc 会收到两个生成器实例，生成两套同名源，报 `CS0101` / `CS0111` / `CS0102` / `CS0756`。

生成器引用按惯例分流：Debug 用 `ProjectReference`，Release 用 `PackageReference`；同版本的包引用会与传递的那份去重。`ReferenceOutputAssembly="true"` 的项目引用会作为项目依赖覆盖传递包，不受影响 —— `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/VeloxDev.Core.Test.csproj` 就属于这种情况。本地 Release 验证用 `VeloxDevLocalCore=true` 经 `Src/Directory.Build.targets` / `Examples/Directory.Build.targets` 统一换成 `ProjectReference`，不要给单个项目加无条件项目引用。
