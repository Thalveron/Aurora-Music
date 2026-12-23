# 第三方组件与许可证清单

本清单用于发布前许可审计；最终法律意见仍需人工确认。

| 组件 | 版本 | 许可证 | 分发形式/位置 |
|---|---|---|---|
| Aurora Music | 0.4.x | GPLv3-or-later（随项目 NOTICE） | 应用 |
| libmpv | 2026-11-27-git-1eab28e7b5（LGPL 构建） | LGPL-2.1-or-later；内部 FFmpeg 为 LGPL-3.0 | `mpv/libmpv-2.dll`、`licenses/MPV-LICENSE.txt`、`licenses/MPV-SOURCE.txt` |
| LibVLC | 3.0.24 | LGPL-2.1+ | `vlc/`（安装包） |
| vlcj | 4.8.3 | GPLv2+ | `lib/` |
| jaudiotagger | 3.0.1 | LGPL-2.1+ | `lib/` |
| Kotlin / Compose | 2.1.21 / 1.8.2 | Apache-2.0 | `lib/` |
| dr_flac | 0.13.5 | MIT-0 / Public Domain | 静态进 `aurora_audio.dll` |
| minimp3 | 内置 | CC0 | 静态进 `aurora_audio.dll` |
| libopus | 1.5.2 | BSD-3-Clause | 静态进 `aurora_audio.dll` |
| FFmpeg | 7.1.1 | LGPL-2.1+ | `avutil-59.dll` / `avcodec-61.dll` / `avformat-61.dll` |
| libsoxr (SoX Resampler) | 0.1.3 | LGPL-2.1 | `libsoxr.dll`、`licenses/SOXR-LICENSE.txt` |
| ASIO SDK | 2.3 | GPLv3（本项目选择） | 静态进 `aurora_audio.dll` |
| FlexASIO | 1.10b | GPLv3 | **仅测试机安装，不随 Aurora 分发** |
| Scream | 4.0 | MS-PL | **仅测试尝试，未安装成功，不分发** |

## 文件位置

- 安装目录：`aurora_audio-NOTICE.txt`、`licenses/OPUS-LICENSE.txt`、`licenses/FFMPEG-LICENSE.txt`、`licenses/ASIO-LICENSE.txt`、`licenses/MPV-LICENSE.txt`、`licenses/MPV-SOURCE.txt`、`licenses/LGPL-3.0.txt`。
- 源码：`desktop/native/third_party/`。
- FFmpeg 共享库与 `aurora_audio.dll` 同目录；替换这些 DLL 即可重链接，无需重编主 DLL。
- 构建/哈希：`docs/DEPENDENCIES.md`、`desktop/native/dependencies.lock`。

## 尚未完成

- FFmpeg/ASIO 最终法律审计（链接方式、源提供、商标准入）。
- libmpv 为 zhongfly LGPL 构建；源提供和 LGPL-3.0 FFmpeg 义务需最终法务确认。
- DLL/安装包代码签名（未提供证书）。
- 发布前完整第三方源码/构建脚本打包清单。
