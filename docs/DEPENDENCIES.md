# 依赖与可复现构建

本文件记录构建 `aurora_audio.dll` 所需的第三方依赖、许可证和 SHA-256。所有下载均来自官方发布页；构建脚本会校验下载文件哈希。

## 运行时/构建依赖

| 组件 | 版本 | 用途 | 许可证 | 来源 |
|---|---|---|---|---|
| Kotlin | 2.1.21 | 应用语言 | Apache-2.0 | Gradle 插件 |
| Compose Desktop | 1.8.2 | UI | Apache-2.0 | JetBrains |
| JDK | 21 | 运行时/编译 | GPLv2+CE | 本地 `.devtools/jdk21` |
| vlcj | 4.8.3 | LibVLC 绑定 | GPLv2+ | Maven |
| LibVLC | 3.0.24 | 兼容输出/解码 | LGPL-2.1+ | 安装包 |
| jaudiotagger | 3.0.1 | 标签/时长 | LGPL-2.1+ | Maven |
| w64devkit / GCC | 2.11.0 / 16.2.0 | 原生构建 | 各自许可证 | 本地工具链 |
| dr_flac | 0.13.5 | FLAC | MIT-0/Public Domain | 源码内置 |
| minimp3 | 最新内置 | MP3 | CC0 | 源码内置 |
| libopus | 1.5.2 | Ogg Opus | BSD-3-Clause | https://downloads.xiph.org/releases/opus/opus-1.5.2.tar.gz |
| FFmpeg | 7.1.1 | ALAC/AAC（共享 DLL） | LGPL-2.1+ | https://ffmpeg.org/releases/ffmpeg-7.1.1.tar.xz |
| libsoxr | 0.1.3 | 必需采样率转换（共享 DLL） | LGPL-2.1 | https://github.com/chirlu/soxr/archive/refs/tags/0.1.3.tar.gz |
| libmpv | 2026-11-27-git-1eab28e7b5 | 默认开源播放引擎（共享 DLL） | LGPL-2.1+ / FFmpeg LGPL-3.0 | https://github.com/zhongfly/mpv-winbuild/releases/tag/2026-11-27-1eab28e7b5 |
| ASIO SDK | 2.3 (2025) | ASIO 软件层（计划） | GPLv3 或 Steinberg 商业许可 | https://github.com/audiosdk/asio |
| Microsoft.Graphics.Win2D | 1.3.2 | 自定义背景高斯模糊 | MIT | https://www.nuget.org/packages/Microsoft.Graphics.Win2D |

## SHA-256

```
opus-1.5.2.tar.gz        65c1d2f78b9f2fb20082c38cbe47c951ad5839345876e46941612ee87f9a7ce1
ffmpeg-7.1.1.tar.xz      733984395e0dbbe5c046abda2dc49a5544e7e0e1e2366bba849222ae9e3a03b1
asio-sdk.zip             07425640e9bb5810133f74fcc77350d7249c3147ea513fc953f4a1779a2893b3
libopus.a                2f3d8d05615911926d5f12fa8b9441944122046ca9755af93064a8e46b2bd619
avutil-59.dll            637ffa94b2b89d65d597e52fc62242d1c89f9275867c6378b4d0a63e135af0c1
avcodec-61.dll           600690bbec43f835bcc7ed924d0ee5e38f5d4e89e7d4eff08c5f5c0fb35918cd
avformat-61.dll          3f43e513a1f5b4f7123913107faeee30a5edb72b04b3c890f43eb40c3705f448
libsoxr.dll              e8cce1143dbe3856145ce5d3c90f78e68a207952f551eeede6f0f67cc1c471e0
libmpv-2.dll             829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c
mpv-lgpl archive         a9476cc15ab1b8d486307ba1fd5066a4e44ce40d86a103a51e9c0608f226d2ba
```

机器可读副本：`desktop/native/dependencies.lock`。

## 构建顺序

```text
desktop/native/build-opus.cmd       # 下载/解压/构建 libopus.a（校验 SHA-256）
desktop/native/build-ffmpeg.cmd     # 下载/解压/构建最小 FFmpeg 静态库
desktop/native/build.cmd            # 链接 aurora_audio.dll
desktop/native/build-asio.cmd       # 下载/解压 ASIO SDK（校验 SHA-256）
desktop/native/build-asio-probe.cmd # 构建只枚举、不播放的 ASIO probe
```

libmpv 不在构建期编译；固定下载 zhongfly LGPL 构建的 `libmpv-2.dll` 放入
`desktop/mpv/`，哈希记录在 `dependencies.lock`，由安装包原样分发。

## FFmpeg 配置（许可相关）

```text
--disable-everything --disable-x86asm --disable-network --disable-programs
--disable-doc --disable-avdevice --disable-swscale --disable-swresample
--disable-postproc --disable-avfilter --enable-avcodec --enable-avformat
--enable-avutil --enable-decoder=alac --enable-decoder=aac
--enable-demuxer=mov --enable-demuxer=aac --enable-parser=aac
--enable-protocol=file --enable-static --disable-shared
--disable-autodetect --disable-iconv --disable-zlib
```

- 无 GPL 组件；FFmpeg 以 LGPL-2.1+ 使用。
- FFmpeg 现在以 **共享 DLL** 分发：`avutil-59.dll`、`avcodec-61.dll`、`avformat-61.dll` 与 `aurora_audio.dll` 同目录；`NativeAudio` 按依赖顺序显式 `System.load`。
- LGPL 可重链接：替换同目录 FFmpeg/libsoxr DLL 即可，无需重编 `aurora_audio.dll`；源/构建脚本仍随项目提供。
- libsoxr 使用 CMake 4 时需要将源内 `cmake_minimum_required` 从 3.1 提到 3.5（`build-soxr.cmd` 依赖此兼容补丁）。

## ASIO

- 采用官方 ASIO SDK 2.3 的 **GPLv3** 选项（项目 NOTICE 声明 GPLv3-or-later）。
- 许可证文本：`desktop/native/third_party/ASIO-LICENSE.txt`。
- SDK 已下载并校验；ASIO 输出软件层已链接进 `aurora_audio.dll`，设置页可选择驱动。
- 已用 Realtek ASIO 播放零样本 WAV：72000/72000 帧、0 欠载；**专业 ASIO 硬件验证仍未完成**。
- 集成计划与状态见 `docs/ASIO-PLAN.md`。
