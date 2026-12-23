# Aurora Music Windows — 音频引擎与性能审查（0.3.118）

> 永久规范：[DEVELOPMENT-POLICY.md](DEVELOPMENT-POLICY.md)。真实 DAC、专业 ASIO 硬件、真实 DSD DAC/Native DSD-DoP 硬件验证已永久移出强制验收范围。
> 下文历史段落中的“待硬件/仍未完成/真机未验证”只作技术记录，不是任务、阻塞项或发布门槛。


审查日期：2026-11-27
代码基线：0.3.117（Kotlin 2.1.21 / Compose Desktop 1.8.2 / JDK 21 / vlcj 4.8.3 / LibVLC 3.0.24）
实现版本：0.3.118

## 结论（先看这里）

**现有 LibVLC 3.0.24 引擎无法满足专业 Hi-Fi 的位完美要求，本版本也没有把它伪装成可以。**

在这台机器上用随包 LibVLC 实测：

| 源文件 | 实测输出 |
|---|---|
| WAV 44.1 kHz / 16-bit | `f32l 48000 Hz` |
| WAV 96 kHz / 24-bit | `f32l 48000 Hz` |
| WAV 192 kHz / 24-bit | `f32l 48000 Hz` |

三条链路都经过：WASAPI **共享模式** → `float_mixer` 软件音量 → `samplerate` 重采样到 48 kHz → Windows 混音器/APO。也就是说，源采样率、源位深都没有保留，输出不是位完美。

因此 0.3.118 的目标是：**把真实能力说清楚、把软件侧能消除的处理消除、把不能做的原生部分留出正确接口并如实说明**，而不是宣称达到专业音质（未经验证的宣称本身违反本轮要求）。

## 2026-11-27 追加：WASAPI 独占 spike 已通过

审查时的“无 C++ 工具链”结论已被随后的 spike 修正：已安装便携 **w64devkit 2.11.0（GCC 16.2 / MinGW-w64）**，并用原生 C++ 实测通过 WASAPI 独占：

- Realtek 扬声器：44.1k/16、48k/16、96k/24、192k/24 全部独占打开；
- 16-bit 提交字节与源 WAV **哈希完全一致**；24-bit 以 24-in-32 输出，**有效位 0 错误**；
- 96k/24 连续 20 秒：2015 次事件，**0 late / 0 timeout / 0 starved**；
- 不支持的端点/采样率明确失败，**没有静默回退共享模式**。

详见 [WASAPI-EXCLUSIVE-SPIKE.md](WASAPI-EXCLUSIVE-SPIKE.md)。

因此准确结论应更新为：

- **WASAPI 独占 / 源采样率整数 PCM 输出：已验证可行**（原生 DLL 产品化待做）。
- **仍未完成**：ASIO（SDK/许可）、原生 DSD/DoP（无 DSD DAC 可验证）、DAC 端逐位证明（无环回采集）、8 小时长播、FLAC/ALAC/服务器流整数解码、无缝播放。
- 0.3.118 仍不带原生后端；在原生后端通过完整验证前，不能宣称位完美。

**0.3.119 更新**：原生 WASAPI 独占后端已接入应用（实验性、默认仍为 LibVLC），本地 WAV/FLAC/MP3 走原生整数解码与独占输出；DLL 已随安装包分发（`aurora_audio.dll`）。由于尚未做 DAC 端 loopback 逐位验证，能力面板把位完美标为“未验证”而不是“支持”。服务器流、seek、采样率切换、无缝、ASIO、DSD/DoP、设备选择与 8 小时 soak 仍未完成。

**0.3.120 更新**：已补设备选择（UTF-16 设备名）、原生 seek、暂停/恢复、端点音量，并实测同一引擎在 96k 与 44.1k 之间重开设备；位完美仍未完成 DAC 端验证。

**0.3.121 更新**：修正在连续本地曲目时切换输出设备仍复用旧端点的问题（设备变更重建原生引擎）。

**0.3.122 更新**：服务器歌曲可在 WASAPI 后端下整轨缓冲到临时文件后走原生整数解码；Subsonic 路由、失败回退和 Desk 端到端测试通过。真流式、ALAC/AAC/Opus、gapless、ASIO/DSD 仍未完成。

**0.3.123 更新**：服务器歌曲改为真流式（Kotlin HTTP → DLL 增量解码 → WASAPI 独占），测试证明后半段未发送时已开始播放；临时文件路径移除。ALAC/AAC/Opus、gapless、ASIO/DSD、DAC 验证仍未完成。

**0.3.124 更新**：同采样率/声道/位深的本地曲目支持 gapless（DLL 在 EOF 内切换，Desk 按 `trackSerial` 推进），两首连续播放 0 欠载；不同格式/采样率仍会重开设备。ALAC/AAC/Opus、ASIO/DSD、DAC 验证仍未完成。

**0.3.125 更新**：本地 Ogg Opus 走 libopus 原生解码（48k/16，Ogg 容器解析、pre-skip/end-trim），Opus 播放 0 欠载；Opus 有损，不参与位完美。服务器 Opus、ALAC/AAC/M4A、ASIO/DSD、DAC 验证仍未完成。

**0.3.126 更新**：最小 FFmpeg 7.1.1（LGPL）静态接入，本地 ALAC/AAC 走原生整数解码；ALAC 24-bit 解码 PCM 与源 WAV 哈希完全一致，AAC 0 欠载。服务器 ALAC/AAC、ASIO/DSD、DAC 验证仍未完成。

**0.3.127 更新**：DSF→DoP 数据通路接入，Realtek 176.4k/24 carrier 播放 264,600 帧、0 欠载；只到设备提交层，无 DSD DAC 验证，DFF/ASIO/DAC loopback 仍未完成。

**0.3.128 更新**：无声测试 sink、16 MiB 有界流式缓冲、DFF、DSD128/256 DoP 软件层、HTTP Range 续传/超时看门狗、随机 seek 压力和设备掉线错误上报。ASIO SDK 2.3（GPLv3）已获取并完成驱动枚举 probe，但 ASIO 输出尚未实现；硬件验证仍未完成。

## 验证方法

1. 随包 `vlc.exe` 独立回放 44.1/96/192 kHz 测试 WAV，开启 `--file-logging --log-verbose=2`，读取实际 aout 与格式转换日志（日志见 `.devtools/audio-audit/`）。
2. 检查随包 `plugins/audio_output` 与 `plugins/codec` 实际 DLL，而非只看文档。
3. 用 vlcj/真实 LibVLC 回放测试（`DesktopTest.realDecoderPausesSeeksAdvancesAndResumes`，设置 `AURORA_TEST_VLC` 后执行）验证改动后播放、暂停、seek 仍正常。
4. 启动/内存用同一脚本、同一数据目录、5 次交替启动取中位数；20k 曲库与封面基准见 `PerformanceTest`。
5. 所有结论均来自本机实测日志和代码；**没有**使用“听感更好”“专业级”这类无法验证的表述。

## 实测证据

### 1. 输出格式被强制到 48 kHz float

`vlc-default-96k.log`：

```
wasapi debug: modified format
wasapi debug: buffer size    : 96000 frames
main debug: using aout stream module "wasapi"
main debug: output 'f32l' 48000 Hz Stereo frame=1 samples/8 bytes
main debug: input 's32l' 96000 Hz Stereo frame=1 samples/8 bytes
main debug: using audio volume module "float_mixer"
main debug: using audio output module "mmdevice"
main debug: using audio resampler module "samplerate"
```

44.1 kHz 和 192 kHz 源的日志同样得到 `output 'f32l' 48000 Hz`，说明不是单个文件的问题，而是 WASAPI 共享混音格式的固定结果。

### 2. 插件清单证明没有独占、ASIO、DSD

`plugins/audio_output` 只有：

```
libadummy_plugin.dll  libafile_plugin.dll  libamem_plugin.dll
libdirectsound_plugin.dll  libmmdevice_plugin.dll
libwasapi_plugin.dll  libwaveout_plugin.dll
```

- 没有 ASIO 输出模块。
- `wasapi`/`mmdevice` 插件内部字符串包含 `failed to use mix format`、`unsupported mix format`、`modified format`、`unsupported closest audio format`，没有 exclusive 模式选项；`mmdevice` 只有 `mmdevice-passthrough`（压缩格式 S/PDIF 直通），不是 PCM 位完美。
- `plugins/codec` 中没有任何 DSD/DSF/DFF 解码器；LibVLC 3.0.24 不能解原生 DSD，也不能做 DoP。

### 3. 修改前主播放链还有两处非中立处理

- **+15% 软件增益**：`Player.volume()` 把 UI 0–100 映射到 VLC 0–115。UI 显示 100% 时实际 +1.2 dB，可能削波；任何非 100% 音量都经过 `float_mixer` 处理。
- **默认插入 `scaletempo`**：VLC 默认 `--audio-time-stretch`，即使 1.0 倍速也会走时间伸缩 DSP。修改前日志可见 `using audio filter module "scaletempo"`。

0.3.118 已修：音量严格限制在 0–100（100 = unity），LibVLC 启动参数加入 `--no-audio-time-stretch`；修改后日志不再出现 scaletempo，但 float 转换、采样率转换、软件音量仍在——因此仍不宣称位完美。

## 0.3.118 已实现

1. **统一音频引擎抽象层**（`AudioEngine.kt` + `Player.kt`）
   - `AudioEngine` 接口：`play/pause/seek/stop/volume/state/time/length/seekable/syncStartupVolume/close`。
   - `AudioCapabilities`：独占、位完美、跟随源采样率、原生 DSD、DoP、无缝、软件音量、真实输出路径、限制列表。
   - `AudioEngines.create()` 工厂；后续原生 WASAPI/ASIO 后端实现同一接口即可接入 `Desk`/UI，不需要动业务层。
2. **能力如实上报 UI**（设置 → 音频输出）
   - 当前引擎：LibVLC 3.0.24 · WASAPI 共享模式 → 系统混音器（实测 f32 / 48000 Hz）。
   - WASAPI 独占 / 位完美 / 跟随源采样率 / 原生 DSD·DoP / 无缝播放：全部明确标为“不可用”。
   - 不提供会被静默降级的“位完美开关”；说明文字明确告知当前是兼容输出而非专业 Hi-Fi 输出。
   - 音频线程说明：LibVLC/WASAPI 使用原生线程，不在 JVM GC 或 UI 线程上；应用没有把音频回调放进 JVM（现有 vlcj 用法不注册 JVM 音频回调）。
3. **原始音频优先策略**
   - `AudioEngines.streamUrl()`：服务器歌曲默认 `format/maxBitRate` 都不加（原始流）；只有用户在设置里显式选择非 0 码率才向 Subsonic 请求转码。
   - 本版本之前该码率设置是“死设置”（UI 存在但播放不生效）；现在既尊重用户显式授权，也在设置里红字提示“已启用服务器转码，播放的不再是原始音频流”。
   - 本地文件、服务器下载（`download`）、Jellyfin `static=true` 均保持原始字节。
4. **封面内存治理**（`Widgets.kt`）
   - 旧：最多 300 张、按 320 px 或本地原图尺寸常驻；1600×1200 封面单张解码后 7.3 MiB，且本地大图没有上限。
   - 新：按“解码后字节”做 32 MiB LRU；统一缩略图到行高 2 倍（64–160 px）；服务器封面按需请求更小的尺寸；正在播放/背景图也限制到 512/1920 px。
   - 实测 1600×1200 封面：7500 KiB → 48 KiB 缩略图；20k 曲库下进程 Working Set 345.4 MB（旧 360.9 MB）。
5. **安装体积**（`package.py` / `make_payload.py`）
   - 保留完整 JRE 和音频/解码插件，移除音频播放不可达的 VLC 组件：`locale`（41.9 MiB）、Qt GUI（18.9 MiB）、视频输出/滤镜/字幕/可视化/stream_out/access_output 等。
   - VLC 目录 187.9 → 97.5 MiB；安装后文件 404.7 → 314.4 MiB；安装包 202,886,691 → 166,003,262 字节（-18.2%）。
   - 播放回归：真实 LibVLC 回放测试 + 安装版 v0.3.118 实际启动均通过。

## 性能基准（本机实测）

测试机：i5-13600KF / 20 线程 / Windows 11 26300；同一脚本、同一数据目录；旧=已安装 0.3.117，新=已安装 0.3.118。

| 指标 | 0.3.117 | 0.3.118 | 变化 |
|---|---|---|---|
| 冷启动到窗口（5 次中位） | 1507 ms | 1518 ms（首次冷启动 3729 ms，系统缓存/杀软扫描） | 噪声范围内，无回退 |
| 空库 Working Set | 360.9 MB | 345.4 MB | -15.5 MB（-4.3%） |
| 空库 Private Bytes | 518.4 MB | 505.9 MB | -12.5 MB（-2.4%） |
| 20k 曲库 Working Set | 412.0 MB | 394.7 MB | -17.3 MB（-4.2%） |
| 20k 曲库 Private Bytes | 560.3 MB | 553.4 MB | -6.9 MB（-1.2%） |
| 空闲 CPU（20 线程占比） | 0.98% | 1.09% | 噪声范围内 |
| 20k 曲库 JSON 加载 | — | 54.7 ms | `PerformanceTest` |
| 20k 曲库写入 / 分组 / 过滤 | — | 28.2 / 6.5 / 11.8 ms | `PerformanceTest` |
| 安装包体积 | 202,886,691 B | 166,003,262 B | -36.9 MB（-18.2%） |
| 安装后占用 | 404.7 MiB | 314.4 MiB | -90.4 MiB（-22.3%） |

修复组合尝试记录：

- jlink 精简运行时：61 MiB（原 JRE 144.8 MiB），但**启动 1.51 s → 1.70–1.74 s**（含 CDS 也如此），安装包只小约 2 MB。已放弃，保留完整 JRE；启动速度优先。
- VLC 裁剪：安装包缩小 36.9 MB，启动/播放回归通过，保留。

**没有测量的项（不宣称）**：界面 FPS、音频缓冲欠载次数、8 小时长播稳定性、真实 DAC 位完美比对。原因：本构建没有帧/欠载遥测；位完美需要独占后端 + 环回采集/专用 DAC 才能验证，当前 WASAPI 共享链路本身就不满足前提。下一阶段必须补这些仪器与硬件测试，才能宣称相关数字。

## 专业音频要求逐项判定

| 要求 | 现状 | 原因 |
|---|---|---|
| WASAPI 独占 | ❌ | LibVLC 3.0.24 的 WASAPI 只有共享模式，插件无 exclusive 选项 |
| ASIO | ❌ | 随包无 ASIO 输出插件；本机无 ASIO SDK/编译工具链 |
| PCM 位完美 | ❌ | 强制 float32、48 kHz 重采样、Windows 共享混音、软件音量 |
| 原始采样率切换 | ❌ | 所有源被重采样到系统混音率；VLC 无逐曲设备重启 API |
| 原生 DSD / DoP | ❌ | LibVLC 3.0.24 无 DSD 解码/DoP 输出 |
| 高解析解码 | ⚠️ 部分 | 能解 24-bit PCM，但输出端降为 f32/48 kHz |
| 无缝播放 | ❌ | 单 MediaPlayer + 100 ms 轮询 ENDED 后重新 play；VLC 3 无 next-media 预载 API |
| 原始音频流优先 | ✅ | 默认不加 `format/maxBitRate`；转码仅在用户显式选择码率后发生 |
| 不静默降级 | ✅ | 能力面板明确标注不可用；不提供假的位完美模式 |
| 音频线程隔离 | ✅ 基本 | 音频在 LibVLC 原生线程；应用不使用 JVM 音频回调 |

## 为什么本轮没有直接交付原生 WASAPI/ASIO 引擎

不是“不想做”，而是本机无法完成可信的实现与验证：

1. **没有 C++ 工具链/Windows SDK**：`cl`、`clang`、`cmake`、`msbuild` 均不存在，`C:\Program Files (x86)\Windows Kits\10\Include` 不存在。无法编译、链接、签名原生 DLL。
2. **没有 ASIO SDK**：本机注册表有 `Realtek ASIO` 驱动，但 ASIO SDK 头文件/许可不在环境中；ASIO SDK 的再分发条款也需要单独合规审查。
3. **LibVLC 3 本身没有独占/DSD 路径**：即使写 Kotlin/JNA 包装，也只能在共享模式上打转；要位完美必须自建原生输出与整数 PCM 通路。
4. **JVM 回调不适合实时音频**：用 JNA 回调把音频样本拉进 JVM 会受 GC/ safepoint 影响，违背“实时音频线程与 JVM 隔离”的要求；正确做法是原生 DLL 内完成回调，JNI 只做控制面。
5. **位完美无法在当前链路验证**：共享混音下没有“参考位流”可对比；需要独占输出 + WASAPI loopback 或支持 DSD 的 DAC 做逐位比对。
6. **没有硬件测试矩阵**：本机是板载 Realtek + USB 通用音频 + 虚拟声卡（Nahimic/Steam/NVIDIA），虚拟混音器本身就会改变数据；不能用它宣称专业输出。

## 原生引擎落地计划（下一阶段）

1. **`aurora_audio.dll`（C++20 / MSVC 2022 + Windows SDK 10）**
   - WASAPI Exclusive：`IAudioClient3` 事件驱动；`WAVEFORMATEXTENSIBLE`；16/24/32-bit 整数；按源采样率协商，不做 SRC；失败返回明确错误码，绝不回退共享模式。
   - 预分配环形缓冲；原生音频线程只做 memcpy/DMA 提交，不分配、不锁、不调用 JVM。
   - JNI 控制面：`open/close/play/pause/flush/setVolume(仅硬件或禁用)/queryLatency`。
2. **ASIO 后端**：ASIO SDK（许可审查后进行）；驱动枚举、缓冲大小、DSD 直通（驱动支持时）；ASIO 与 WASAPI 二选一，独占设备互斥。
3. **整数 PCM 解码路径**：WAV/FLAC/ALAC/DSD 用原生解码器输出整数样本（FLAC/ALAC 可用 libFLAC/libalac 或 ffmpeg，需处理 LGPL/GPL 合规）；其他格式继续走 LibVLC 兼容后端。
   - 另一条可选路线：libvlc 自定义 audio callback 只做 PCM 抓取，但 VLC 内部仍会 float 化；仅适合兼容路径，不作为位完美路径。
4. **DSD/DoP**：DSF/DFF 原生读取；DoP 64/128 打包；驱动不支持时 UI 明确报错，禁止静默转 PCM。
5. **无缝播放**：原生引擎在同一设备流中预解码下一曲；源采样率变化时明确提示并短暂停流（不做隐藏重采样）。
6. **验证门禁**：
   - 生成 16/44.1、24/96、24/192、DSD64/128 测试信号；WASAPI loopback 采集后与源逐位比较（PCM）或 DoP 帧校验。
   - 8 小时 soak、欠载计数、CPU/内存曲线、设备热插拔、采样率切换。
   - 至少两块独立 DAC（板载 Realtek 与一台 USB DAC）实测，并记录驱动/固件。
   - 未通过上述测试前，能力面板保持“不可用”。

## 复现方式

```powershell
# 音频链路日志（随包 VLC）
vlc.exe --no-video -I dummy --play-and-exit --no-audio-time-stretch `
        --file-logging --logfile=out.log --log-verbose=2 test-96000-24.wav

# 真实 LibVLC 回放回归（会短暂发声）
$env:AURORA_TEST_VLC = "…\payload\Aurora Music\vlc"
.\devtools\build.ps1 cleanTest test --tests "aurora.DesktopTest.realDecoderPausesSeeksAdvancesAndResumes"

# 性能基准
powershell -ExecutionPolicy Bypass -File .devtools\perf\installed.ps1
```

## 涉及文件

- `desktop/src/main/kotlin/aurora/AudioEngine.kt`（新增：抽象层/能力/流策略/音量策略）
- `desktop/src/main/kotlin/aurora/Player.kt`（LibVLC 后端，去掉 time-stretch，音量 unity）
- `desktop/src/main/kotlin/aurora/Desk.kt`（引擎工厂、原始流/显式转码、状态映射）
- `desktop/src/main/kotlin/aurora/SettingsScreen.kt`（音频输出能力面板、转码警告）
- `desktop/src/main/kotlin/aurora/Widgets.kt`（封面缩略图与 32 MiB 字节预算缓存）
- `desktop/src/main/kotlin/aurora/Subsonic.kt`、`Main.kt`、`ServerLibrary.kt`（按尺寸取图/解码）
- `desktop/packaging/package.py`、`.devtools/make_payload.py`（VLC 裁剪、运行时策略）
- 测试：`AudioEngineTest`、`AudioSettingsTest`、`CoverCacheTest`、`PerformanceTest`、`PlaylistPageTest`
