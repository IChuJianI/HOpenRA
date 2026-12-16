<p align="center"><img src="store/icon_1024.png" width="120" alt="HOpenRA"></p>

# HOpenRA

把 [OpenRA](https://www.openra.net) 的《红色警戒》移植到 HarmonyOS / OpenHarmony 2in1 的原生应用（应用名 HOpenRA，应用内显示 OpenRA · RA）。

- 目标平台：HarmonyOS 2in1（已在 MateBook Pro HAD-W24 / HarmonyOS 7.0.0 上运行）
- 范围：仅 `ra` mod（含遭遇战、战役、中文）
- 运行时：社区 .NET 11 **NativeAOT** 共享库，不使用 JIT
- 平台层：ArkTS（XComponent/输入/权限/资源解包）+ C++（EGL、OHAudio、OHInput 光标）

## 截图

| 主菜单 | 多人游戏大厅 | 战场 |
| :---: | :---: | :---: |
| ![主菜单](store/promo/pc_01_mainmenu.png) | ![大厅](store/promo/pc_02_lobby.png) | ![战场](store/promo/pc_03_battle.png) |

截图为 HarmonyOS 2in1 本机运行画面，不含零售版音乐与过场视频素材。

## 仓库结构

| 路径 | 内容 |
| --- | --- |
| `entry/` | 鸿蒙应用（ArkTS 页面、native 平台层、资源 rawfile） |
| `OpenRA-bleed/` | 上游 OpenRA `bleed` 源码镜像（参考用） |
| `ohos/derived/OpenRA/` | 派生引擎源码（实际构建使用，改动只在此树） |
| `ohos/*.py`, `ohos/*.sh` | 资源打包、AOT 构建、汉化合并脚本 |
| `ohos/OpenRA.Ohos.Aot/` | NativeAOT 发布工程 |
| `AppScope/`, `build-profile.sample.json5` | 应用配置与本地签名配置模板 |
| `store/` | GitHub 用宣传图与应用图标 |

`ohos/third_party/`、预编译库与生成资源不随仓库提交（见 `.gitignore`）。`OpenRA-bleed/` 中受限字体 `ZoodRangmah.ttf`（仅限教育用途）、`Dune2k.ttf`（无明确再分发许可）及上游 `AGENTS.md` 保留在本地但不纳入 Git，`mods/ra/mod.yaml` 与 `mods/d2k/mod.yaml` 已改为引用 `common|FreeSansBold.ttf`。`build-profile.json5`（含本机证书路径与口令）、`local.properties`、`ohos/tools/promo_src/` 也只保留在本地。

## 构建

前置：DevEco / hmos-clt SDK、社区 .NET 11 OHOS NativeAOT 工具链、原生自编的 FreeType / OpenSSL / Lua。

```sh
# 0. 本地配置（首次）
cp build-profile.sample.json5 build-profile.json5
# 在 DevEco Studio 中为 default 产品生成或选择签名

# 1. 引擎（约 10 分钟）
sh ohos/build_aot.sh

# 2. 资源包
python3 ohos/package_glsl.py
python3 ohos/package_mods.py
python3 ohos/package_zh.py

# 3. HAP
hvigorw clean assembleHap --no-daemon
```

可选素材：`entry/src/main/resources/rawfile/scores.mix`、`cscores.mix` 由用户本地提供（零售版音乐，不随仓库分发）；缺失时游戏无音乐但不影响运行。

RA 免费内容包同样不随仓库分发：从 OpenRA 内容服务获取后，将 `allies.mix`、`conquer.mix`、`cnc/`、`expand/` 等条目按原布局打包为 `entry/src/main/resources/rawfile/ra-content.zip`。

字体：Noto Sans SC（SIL OFL 1.1）不随仓库提交，需放入 `ohos/derived/OpenRA/mods/common/fonts/`；该目录已随仓库提供 `OFL.txt`。汉化 ftl 已在 `mods/*/fluent/zh-CN/` 中。

## 已知限制

- 过场/简报视频需要零售版 `movies.mix`，本项目不附带；缺少时自动跳过视频继续任务。
- 当前只支持 RA，不支持其他 mod；只针对 2in1 桌面形态。
- 音乐素材版权归其权利人，仓库与 Release 均不包含。

## 许可与致谢

本项目以 **GPL-3.0-or-later**（GPLv3 或更高版本）发布，完整文本见 [LICENSE](LICENSE)。第三方组件与素材的摘要声明见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)，全部许可证全文与版权声明见 [THIRD_PARTY_LICENSES.txt](entry/src/main/resources/rawfile/THIRD_PARTY_LICENSES.txt)（该文件也打包进应用，可在游戏内“许可证”页面查看）。

- OpenRA 引擎与 RA mod：Copyright (c) The OpenRA Developers and Contributors（GPL-3.0-or-later）
- 简体中文译文：OpenRA_Simplified_Chinese 项目贡献者（GPL-3.0-or-later），部分战役简报源自 RASC 中文项目（GPL-3.0）
- 字体：Noto Sans SC（Copyright 2014-2021 Adobe，SIL OFL 1.1）；GNU FreeFont（Copyright (C) 2002-2009 Free Software Foundation，GPL-3.0-or-later WITH Font-exception-GPL）
- FreeType 2.13.3（FreeType License）、OpenSSL 3.0.15（Apache-2.0）、Lua 5.1.5（MIT）、Eluant（MIT）
- OpenAL-CS 1.0.23（LGPL-2.0-only AND Zlib）；OpenAL 1.1 兼容混音器为本项目自行实现
- .NET NativeAOT Runtime 11.0.0-rc.1（MIT）、libc++/LLVM（Apache-2.0 WITH LLVM-exception）
- NuGet 库：MIT 组件、TagLibSharp（LGPL-2.1-only）、MP3Sharp（LGPL-3.0-only），完整清单见第三方声明
- RA 游戏素材来自 2008 年 Electronic Arts Red Alert 免费发布版，版权归其权利人所有，不属于 GPL 许可范围

本项目与 Electronic Arts Inc. 无关联；"Command & Conquer" 与 "Red Alert" 为其各自权利人的商标。

作者：李晨（[IChuJianI](https://github.com/IChuJianI)）  
项目地址：https://github.com/IChuJianI/HOpenRA  
联系邮箱：3093376617@qq.com