# NOTICE — 来源与许可

## 上游

- **项目**：lupanostefano/Gravitone（Windows 上的 macOS 风格 Dock）
- **地址**：<https://github.com/lupanostefano/Gravitone>
- **授权**：MIT License
- **版权**：Copyright (c) 2026 Stefano Lupano

本项目以它的代码为起点（MIT 许可证），此后独立开发与维护；使用、修改与再分发均按其 MIT 许可证进行。
本项目与上游作者无隶属、无背书关系；上游作者不对本项目的任何改动负责。

## 本项目的改动归属

- **修改者**：sujiu0616-art
- **修改版权**：Copyright (c) 2026 sujiu0616-art（仅限相对上游新增/修改的部分，MIT 许可）
- **主要改动清单**：见 [README.md](README.md) 的「相对上游做了什么」一节。

## 参考思路（未复制代码）

- **MyDock** — <https://github.com/glitch-cmyk658/MyDock>（MIT）：菜单栏状态区的语义化配色、启动台的拼音首字母搜索、控制中心布局思路。

## 第三方组件

当前应用工程没有第三方运行时 NuGet 依赖；自包含发布包会捆绑 .NET 10 运行时与 Windows SDK WinRT 投影
（`Microsoft.Windows.SDK.NET.dll`、`WinRT.Runtime.dll`），分别按 Microsoft .NET Library License 与
Microsoft Windows SDK License 分发，许可原文随程序放在 `licenses/`（见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)
与 [licenses/README.md](licenses/README.md)）。早先由上游引入的 **ManagedShell**（托盘/菜单栏阶段）与
**Vortice.Windows**（genie 动画）都已随对应功能移除。

## 商标与美术

macOS、Finder、Launchpad 是 Apple Inc. 的商标；Windows 是 Microsoft Corporation 的商标。
本项目与 Apple、Microsoft 均无关联。图标与美术资源来自上游项目或各自应用的原始图标。
