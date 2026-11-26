# 第三方组件与素材声明

HOpenRA（OpenRA 鸿蒙移植版）  
Copyright (C) 2026 李晨  
https://github.com/IChuJianI/HOpenRA

本应用是自由软件，依据 GNU 通用公共许可证第 3 版或更高版本（GPLv3）发布。GPLv3 完整文本见 [LICENSE](LICENSE)，应用包内也随附 `COPYING`。完整源代码与构建脚本随本项目仓库提供。

本文件是第三方组件与素材的摘要声明。全部许可证全文、版权声明与第三方声明见 [THIRD_PARTY_LICENSES.txt](entry/src/main/resources/rawfile/THIRD_PARTY_LICENSES.txt)，该文件同时打包进应用。若本摘要与组件自身随附的许可证文件存在差异，以组件自身文件为准。

本应用与 Electronic Arts Inc. 无关联，未获其授权或背书。"Command & Conquer" 与 "Red Alert" 为其各自权利人的商标。

## 1. OpenRA

引擎、Red Alert 模组、界面与游戏逻辑  
Copyright (c) The OpenRA Developers and Contributors  
许可证：GPL-3.0-or-later  
https://www.openra.net  
https://github.com/OpenRA/OpenRA

## 2. 简体中文翻译

界面与地图文案译文来自 OpenRA_Simplified_Chinese 项目贡献者，部分战役简报译文源自 RASC 中文项目。

- https://github.com/Janlhin/OpenRA_Simplified_Chinese（GPL-3.0-or-later）
- https://gitee.com/CastleJing/OpenRA_rasc（GPL-3.0）

## 3. 字体

- Noto Sans SC — Copyright 2014-2021 Adobe (http://www.adobe.com/), with Reserved Font Name 'Source' — 许可证：SIL Open Font License 1.1 — 完整 OFL 文本随字体提供：`mods/common/fonts/OFL.txt`，并收录于 `THIRD_PARTY_LICENSES.txt`
- GNU FreeFont（FreeSans / FreeSansBold）— Copyright (C) 2002, 2003, 2005, 2008, 2009 Free Software Foundation — 许可证：GPL-3.0-or-later WITH Font-exception-GPL — 字体嵌入例外见 `THIRD_PARTY_LICENSES.txt`；GPLv3 全文见 `COPYING` — https://www.gnu.org/software/freefont/

## 4. FreeType 2.13.3

Copyright (c) The FreeType Project  
许可证：FreeType License（FTL）  
https://freetype.org  
完整文本见 [THIRD_PARTY_LICENSES.txt](entry/src/main/resources/rawfile/THIRD_PARTY_LICENSES.txt)

## 5. OpenSSL 3.0.15

Copyright (c) The OpenSSL Project Authors  
许可证：Apache License 2.0  
https://www.openssl.org  
完整文本见 [THIRD_PARTY_LICENSES.txt](entry/src/main/resources/rawfile/THIRD_PARTY_LICENSES.txt)

## 6. Lua 5.1.5

Copyright (C) 1994-2012 Lua.org, PUC-Rio  
许可证：MIT  
https://www.lua.org  
完整文本见 [THIRD_PARTY_LICENSES.txt](entry/src/main/resources/rawfile/THIRD_PARTY_LICENSES.txt)

## 7. Eluant

Copyright (c) 2013 Chris Howie  
许可证：MIT  
https://github.com/ChrisHowie/Eluant  
完整文本见 [THIRD_PARTY_LICENSES.txt](entry/src/main/resources/rawfile/THIRD_PARTY_LICENSES.txt)

## 8. OpenAL-CS（OpenRA 修改版）1.0.23

Copyright (c) 2014-2015 Ethan Lee  
Copyright (c) Creative Labs  
许可证：LGPL-2.0-only AND Zlib  
https://github.com/OpenRA/OpenAL-CS  
完整文本见 [THIRD_PARTY_LICENSES.txt](entry/src/main/resources/rawfile/THIRD_PARTY_LICENSES.txt)

本应用不包含 OpenAL Soft 的原生二进制文件；OpenAL 1.1 兼容混音器由本项目自行实现，源代码位于 [entry/src/main/cpp/audio/soft_oal.cpp](entry/src/main/cpp/audio/soft_oal.cpp)，按 GPLv3 发布。

## 9. .NET NativeAOT Runtime 11.0.0-rc.1

Copyright (c) .NET Foundation and Contributors  
许可证：MIT  
https://dotnet.microsoft.com  
完整 MIT 文本与 .NET Runtime 第三方声明见 [THIRD_PARTY_LICENSES.txt](entry/src/main/resources/rawfile/THIRD_PARTY_LICENSES.txt)

## 10. libc++ / LLVM

Copyright (c) The LLVM Project  
许可证：Apache License 2.0 WITH LLVM-exception  
https://llvm.org  
完整文本见 [THIRD_PARTY_LICENSES.txt](entry/src/main/resources/rawfile/THIRD_PARTY_LICENSES.txt)

## 11. 随 AOT 分发的托管库

以下库由 NativeAOT 链接进 `OpenRA.Ohos.Aot.so`：

MIT 许可：

- DiscordRichPresence 1.2.1.24 — Copyright (c) Lachee — https://github.com/Lachee/discord-rpc-csharp
- Linguini.Bundle 0.8.1 / Linguini.Shared 0.8.0 / Linguini.Syntax 0.8.0 — Copyright (c) Daniel Fath 2021 — https://github.com/Ygg01/Linguini — 双许可 MIT OR Apache-2.0，本项目按 MIT 使用
- Microsoft.Extensions.DependencyModel 10.0.0 — Copyright (c) .NET Foundation and Contributors — https://dot.net
- Mono.NAT 3.0.4 — Copyright (C) 2006 Alan McGovern, Copyright (C) 2007 Ben Motmans, Copyright (C) 2013 Nicholas Terry — https://github.com/mono/Mono.Nat
- Newtonsoft.Json 13.0.1 — Copyright (c) 2007 James Newton-King — https://www.newtonsoft.com/json
- NVorbis 0.10.5 — Copyright (c) 2020 Andrew Ward — https://github.com/NVorbis/NVorbis
- Pfim 0.11.3 — Copyright (c) Nick Babcock — https://github.com/nickbabcock/Pfim
- SharpZipLib 1.4.2 — Copyright (c) 2000-2022 SharpZipLib Contributors — https://github.com/icsharpcode/SharpZipLib
- rix0rrr.BeaconLib 1.0.2 — Copyright (c) 2013 Rico Huijbers — https://github.com/rix0rrr/beacon

LGPL-2.1-only：

- TagLibSharp 2.3.0 — Copyright (c) 2006-2007 Brian Nickel, Copyright (c) 2009-2020 Other contributors — https://github.com/mono/taglib-sharp

LGPL-3.0-only：

- MP3Sharp 1.0.5 — Copyright (c) Robert Burke, Copyright (c) Zane Dubya — https://github.com/Nihlus/MP3Sharp

以上许可证的完整文本与各项目源码地址见 [THIRD_PARTY_LICENSES.txt](entry/src/main/resources/rawfile/THIRD_PARTY_LICENSES.txt)。

## 12. 仅构建期使用、不随二进制分发的组件

- NuGet.CommandLine 6.12.5 — Apache-2.0 — Microsoft Corporation
- Microsoft.DotNet.ILCompiler 11.0.0-rc.1 — MIT — .NET Foundation and Contributors
- Microsoft.NET.ILLink.Tasks 11.0.0-rc.1 — MIT — .NET Foundation and Contributors

这些组件仅用于构建，不链接进应用二进制。

## 13. LGPL 源码与重链接说明

本项目以 NativeAOT 将部分 LGPL 托管库编译进单一原生库。为满足 LGPL 对修改和重链接的要求，项目提供完整源代码、NuGet 依赖清单与构建脚本：

https://github.com/IChuJianI/HOpenRA

上述 LGPL 组件的对应源码可从其项目主页或 NuGet 包获取；用户可修改这些组件及 HOpenRA 源码，并按仓库中的构建脚本重新生成应用。

## 14. 游戏素材

Red Alert 游戏素材来自 2008 年 Electronic Arts 发布的 Red Alert 免费发布版，通过 OpenRA 内容服务镜像获取。素材版权归 Electronic Arts Inc. 或其权利人所有，不属于 GPL 许可范围，也不由 GPL 授予任何权利。本应用仅按该免费发布版的既有条件随附这些素材，供个人非商业使用。

本应用不包含音乐（`scores.mix`、`cscores.mix`）或影片（`movies.mix`）。

## 15. 其他

本应用使用的系统组件（OHAudio、OHInput、图形驱动等）由设备系统提供，不属于本项目的分发范围。

所有第三方软件均按“原样”提供，不附带任何明示或暗示的担保。各许可证中的责任限制条款适用于相应组件。