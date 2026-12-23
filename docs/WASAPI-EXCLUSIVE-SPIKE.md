# WASAPI 独占可行性 spike（2026-11-27）

> 永久规范：[DEVELOPMENT-POLICY.md](DEVELOPMENT-POLICY.md)。真实 DAC、专业 ASIO 硬件、真实 DSD DAC/Native DSD-DoP 硬件验证已永久移出强制验收范围。
> 下文历史段落中的“待硬件/仍未完成/真机未验证”只作技术记录，不是任务、阻塞项或发布门槛。


## 结论

**WASAPI 独占输出在本机可行，而且不是“理论可行”：已用原生 C++、真实声卡、源采样率 44.1/48/96/192 kHz 实际播放验证。**

- 44.1/16、48/16：**提交到 WASAPI 的字节与源 WAV 完全一致**（FNV-1a 哈希相同）。
- 96/24、192/24：Realtek 只接受 **24-valid-in-32**（24 位有效位左对齐放入 32 位容器），逐样本校验 **0 个有效位错误**。
- Realtek 扬声器、Realtek 数字输出、USB HECATE（48 kHz）都可以独占打开；NVIDIA HDMI 在这些采样率下不可用；Steam 虚拟声卡虽能打开但明显不稳定。
- 全程 **没有静默回退共享模式**：设备/采样率不支持时直接返回错误。
- 20 秒 96 kHz/24-bit 独占长跑：2015 次音频事件，**0 late / 0 timeout / 0 starved**。

这修正了上一轮过于笼统的“做不到”：**阻塞点是工具链和验证条件，不是 Windows/WASAPI 本身。** 现在工具链已装好，PCM 独占通路已跑通；DAC 端逐位证明、ASIO、DSD/DoP 仍未完成（见末尾）。

## 环境与工具链

| 项 | 值 |
|---|---|
| 系统 | Windows 11 26300 / i5-13600KF / 20 线程 |
| 音频端点 | Realtek 扬声器（默认）、Realtek Digital Output、HECATE G4 S PRO USB、NVIDIA HDMI、Steam Streaming |
| 编译器 | 便携 **w64devkit 2.11.0**（GCC 16.2.0，MinGW-w64） |
| 安装位置 | `.devtools/toolchain/w64devkit`（不进入发布包） |
| 头/库 | `mmdeviceapi.h`、`audioclient.h`、`avrt.h` 与 `ole32/uuid/propsys/avrt` 均随工具链提供，无需 MSVC/Windows SDK |

构建：

```bat
cd .devtools\wasapi-spike
build.cmd
```

运行：

```powershell
# 默认端点，按源文件采样率/位深协商独占格式
.\devtools\wasapi-spike\wasapi_exclusive.exe --wav <file.wav>
# 指定端点（编号来自程序枚举）
.\devtools\wasapi-spike\wasapi_exclusive.exe --wav <file.wav> --device 2
```

程序行为：枚举活动渲染端点 → 报告共享混音格式与独占 16/24 位支持 → 用源文件格式初始化独占事件驱动流 → 播放 → 输出缓冲/周期/事件/欠载/哈希/有效位校验。

## 实测结果

### 端点与 44.1 kHz/16-bit 独占支持

| 端点 | 共享混音 | 44.1k/16 独占 |
|---|---|---|
| 扬声器 (Realtek(R) Audio) | 48 kHz / 32-bit | **支持** |
| Realtek Digital Output | 48 kHz / 32-bit | **支持** |
| 扬声器 (Steam Streaming Speakers) | 48 kHz / 32-bit | **支持** |
| 2- HECATE G4 S PRO (USB) | 48 kHz / 32-bit | 不支持 |
| Q27G3G3R3+ (NVIDIA HDMI) | 48 kHz / 32-bit | 不支持 |

### 独占播放矩阵（真实输出）

| 端点 | 源 | 协商结果 | 缓冲/周期 | 事件 | late/timeout/starved | 数据校验 |
|---|---|---|---|---|---|---|
| Realtek 扬声器 | 44.1k/16 | 44.1k/16-bit | 896 帧 / 20.32 ms | 82 | 0 / 0 / 0 | **字节完全一致** |
| Realtek 扬声器 | 48k/16 | 48k/16-bit | 480 帧 / 10 ms | 166 | 0 / 0 / 0 | **字节完全一致** |
| Realtek 扬声器 | 96k/24 | 96k/24-in-32 | 960 帧 / 10 ms | 165 | 0 / 0 / 0 | 24 有效位 0 错误 |
| Realtek 扬声器 | 192k/24 | 192k/24-in-32 | 1920 帧 / 10 ms | 165 | 0 / 0 / 0 | 24 有效位 0 错误 |
| Realtek Digital | 96k/24 | 96k/24-in-32 | 960 帧 / 10 ms | 165 | 0 / 0 / 0 | 24 有效位 0 错误 |
| HECATE USB | 48k/16 | 48k/16-bit | 480 帧 / 10 ms | 151 | 1 / 2 / 0 | 字节完全一致（有抖动） |
| Steam 虚拟 | 192k/24 | 192k/24-bit packed | 1920 帧 / 10 ms | 150 | 141 / 2 / 0 | 字节一致但时间严重超时（2.55 s） |
| **Realtek 扬声器 20 s soak** | 96k/24 | 96k/24-in-32 | 960 帧 / 10 ms | **2015** | **0 / 0 / 0** | 24 有效位 0 错误 |

说明：

- Realtek 独占只接受 **24-in-32**（`wValidBitsPerSample=24`，低 8 位补零）；程序逐样本读回并右移 8 位与源 24-bit 值比较，**0 处不一致**。
- 16-bit 路径是逐字节 `memcpy`，哈希与源文件 PCM 区完全一致。
- 初始 `Initialize` 返回 `AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED (0x88890019)` 是正常的：按文档用 `GetBufferSize` 得到的对齐帧数换算 `REFERENCE_TIME`，重新 `Activate` + `Initialize` 即可。44.1k 对齐为 896 帧（20.32 ms），48k 为 480，96k 为 960，192k 为 1920。
- 事件驱动独占要求 `hnsBufferDuration == hnsPeriodicity` 且非 0；传 0 会得到 `AUDCLNT_E_BUFFER_SIZE_ERROR (0x88890016)`，传不相等会得到 `AUDCLNT_E_BUFDURATION_PERIOD_NOT_EQUAL (0x88890013)`。

## 这证明了什么、没证明什么

**已证明（应用→WASAPI 缓冲区）：**

- 原生 C++ 可以在这台机器上打开 WASAPI 独占，按源采样率输出，不经过共享混音/重采样。
- 整数 PCM 数据在应用侧没有被转换：16-bit 字节一致；24-bit 有效位零误差。
- 设备/采样率不支持时明确失败，没有静默降级。
- Realtek 板载端点在 20 秒 96k/24 运行中无欠载/迟到事件。

**未证明（不能宣称）：**

- **DAC 端位完美**：我们只验证到 `IAudioRenderClient` 提交的数据，没有环回采集/ADC 逐位比对。DAC、驱动、硬件音量仍可能改变数据。
- **ASIO**：未实现/未测试。需要 Steinberg ASIO SDK 和许可；本机只有 Realtek ASIO 驱动，没有外部 ASIO 接口。
- **DSD/DoP**：未实现。没有 DSD DAC/可验证硬件；原生 DSD 需要 DSF/DFF 解码 + DoP 打包，不能拿 Realtek 冒充。
- **长时间稳定性**：只跑了 20 秒；8 小时 soak、热插拔、采样率频繁切换、USB 抖动仍需测。
- **产品级解码**：spike 只读 PCM WAV；FLAC/ALAC/AAC/服务器流、seek/pause、无缝、原生解码仍待接入。
- **虚拟设备/HDMI**：Steam 虚拟设备严重不稳定，NVIDIA HDMI 不支持这些独占格式；产品必须让用户选设备并逐设备验证。

## 下一阶段（原生引擎产品化）

1. **`aurora_audio.dll`（C++）**
   - 复用本次验证的初始化/对齐恢复逻辑；原生音频线程 + 预分配环形缓冲；导出 `open/start/write/flush/stop/close/stats`。
   - 解码线程通过 JNA/JNI 只做控制面写环形缓冲，**音频线程不进入 JVM**。
   - 支持 16/24/32 整数；24-bit 自动选择 packed 或 24-in-32；每次打开记录实际协商格式。
2. **Kotlin 接入**
   - 新增 `WasapiExclusiveEngine : AudioEngine`，`AudioCapabilities` 只有在独占真正打开成功后才报告 `exclusive/bitPerfect/followsSourceSampleRate=true`。
   - 设备选择 UI（含每设备支持的采样率/位深）；失败时明确报错并停在共享/兼容后端，绝不静默回退。
3. **解码路径**
   - 先 WAV；再 FLAC（libFLAC，LGPL，动态链接需合规）或复用 libVLC 的整数 PCM 回调；DSD/DoP 单独实现。
   - 非整数/不支持格式继续走 LibVLC 兼容后端，UI 明示当前不是位完美。
4. **ASIO / DSD**
   - ASIO 需先确认 SDK 许可与目标硬件；DSD 需 DSF/DFF + DoP 及支持 DSD 的 DAC 验证。
5. **验证门禁**
   - WASAPI loopback 或物理回环逐位比对；8 小时 soak；设备矩阵（Realtek 板载 / USB DAC / ASIO 接口）；欠载计数；采样率切换与热插拔。

本次 spike 的代码、日志、测试 WAV 都在 `.devtools/wasapi-spike/`，不进入安装包，也没有改变 0.3.118 的发布内容。

## 追加：原生 DLL + JNA 端到端已跑通

在独立验证程序之后，已经把同一套独占核心封装成 `aurora_audio.dll`，并用 JNA 从 JVM 实测：

- 导出 C API：`aa_open_file` / `aa_open_stream` / `aa_start` / `aa_write` / `aa_finish` / `aa_stop` / `aa_close` / 统计查询 / `aa_decode_hash`。
- 原生音频线程 + 预分配环形缓冲（2 秒容量）+ MMCSS “Pro Audio”；JVM 只做控制面调用，音频线程不进入 JVM。
- 原生整数解码：WAV（16/24/32 PCM、float32）、FLAC（dr_flac，16/24/32）、MP3（minimp3，16-bit）。
- 设备按 endpoint ID 选择；24-bit 自动尝试 packed24 / 24-in-32；失败明确返回错误。
- JNA 绑定已移入主源码（`desktop/src/main/kotlin/aurora/NativeAudio.kt`），测试在测试源码（`WasapiNativeTest.kt`）。

### JVM → DLL → WASAPI 实测（`WasapiNativeTest`，真实播放）

| 文件 | 协商 | 播放帧 | 欠载 | 延迟事件 |
|---|---|---|---|---|
| 44.1k/16 WAV | 44100/16/16, buffer 448 | 66150/66150 | 0 | 1 |
| 44.1k/16 FLAC | 44100/16/16, buffer 448 | 66150/66150 | 0 | 1 |
| 44.1k MP3 | 44100/16/16, buffer 448 | 66150/66150 | 0 | 1 |
| 96k/24 WAV | 96000/24-in-32, buffer 960 | 144000/144000 | 0 | 1 |
| 96k/24 FLAC | 96000/24-in-32, buffer 960 | 144000/144000 | 0 | 1 |
| 192k/24 WAV | 192000/24-in-32, buffer 1920 | 288000/288000 | 0 | 1 |
| 192k/24 FLAC | 192000/24-in-32, buffer 1920 | 288000/288000 | 0 | 0 |
| 44.1k/16 PCM 流（ring buffer） | 44100/16/16 | 44100/44100 | 0 | — |

FLAC 解码正确性：用 `aa_decode_hash` 对 FLAC 解码后的源格式 PCM 计算 FNV-1a，与对应 WAV 的 PCM 逐字节哈希比较：

| 文件 | WAV PCM 哈希 | FLAC 解码哈希 |
|---|---|---|
| 44.1k/16 | `-5450911554055205203` | 相同 |
| 96k/24 | `3442446765335484677` | 相同 |
| 192k/24 | `3997090406006935449` | 相同 |

即 **FLAC 解码结果与源 WAV PCM 完全一致**，再经位深容器转换后送 WASAPI。MP3 为有损格式，不参与逐字节比较。

### 如何复现

```powershell
# 构建 DLL
cd .devtools\wasapi-spike
build-dll.cmd

# 生成测试媒体（需要 .devtools/toolchain/ffmpeg）
# 测试用 WAV/FLAC/MP3 位于 .devtools/wasapi-spike/media

# 运行 JVM 端到端测试
$env:AURORA_WASAPI_DLL = "<repo>\.devtools\wasapi-spike\aurora_audio.dll"
$env:AURORA_WASAPI_MEDIA = "<repo>\.devtools\wasapi-spike\media"
.\devtools\build.ps1 cleanTest test --tests "aurora.WasapiNativeTest"
```

### 0.3.119：已接入应用（实验性）

0.3.119 已把原生后端接入应用并打进安装包：

- 新增 `WasapiExclusiveEngine : AudioEngine`；`Desk` 在设置选择 “WASAPI 独占（实验）” 时，对本机 WAV/FLAC/MP3 走原生引擎，其他格式/服务器流仍走 LibVLC。
- 设置 → 音频输出新增“输出后端”选择；显示原生 DLL 是否找到、独占/位完美（未验证）/跟随源采样率/DSD/无缝的能力状态。
- 独占打开/启动失败会明确 notify 并回退 LibVLC（非位完美），不会静默。
- 原生引擎支持播放、暂停/恢复（`aa_pause/aa_resume`）、端点音量（`aa_set_volume`，非软件音量）；暂不支持 seek。
- `aurora_audio.dll` 已复制到安装目录根（`D:\Aurora-Music\aurora_audio.dll`），应用通过 `-Daurora.vlc` 的父目录自动发现；安装后实测 `path=D:\Aurora-Music\aurora_audio.dll, loaded=true`。
- 安装包 166,409,524 字节；版本 0.3.119；全量测试 84 项通过 / 1 项跳过（真实 VLC 用例未设 `AURORA_TEST_VLC`），其中原生相关 6 项通过。

已经补上的：

1. `WasapiExclusiveEngine` 与 `Desk` 后端切换/回退。
2. 后端选择 UI、DLL 状态与能力面板；位完美显示“未验证”而不是“支持”。
3. 本地 WAV/FLAC/MP3 原生整数解码与独占播放（服务器流仍 VLC）。
4. DLL 安装包集成、`NOTICE` 许可说明、源码随 `desktop/native` 提供。

还没完成：

1. 原生引擎 **seek**、逐曲采样率切换（设备关闭/重开）与无缝播放。
2. 服务器 HTTP 流接入原生整数解码（目前只能本地文件或 PCM 流写入）。
3. ALAC/AAC/Opus 等更多格式的原生整数解码。
4. 输出设备选择 UI（目前只用默认端点）。
5. ASIO、原生 DSD/DoP。
6. DAC 端 loopback/ADC 逐位验证、8 小时 soak、设备热插拔矩阵。
7. DLL 签名与更完整的许可审查。
8. 更多 UI 自动化（播放/切歌/采样率切换）测试。

当前结论：**WASAPI 独占 PCM 通路已进入发布版（实验性、默认关闭），但位完美仍未完成 DAC 端验证，不能宣称专业级位完美输出。**

### 0.3.120 / 0.3.121：设备选择、seek、逐曲采样率切换

- DLL 升级到 0.2：新增 `aa_device_list_w`（UTF-16，避免中文设备名乱码）、`aa_seek`、`aa_set_volume`、`aa_pause/aa_resume`；feeder 在 EOF 后保活，seek 后可继续读取。
- 设置页可枚举并选择输出设备（默认 + 每个活动渲染端点），设备 ID 持久化到 session；设备名使用 UTF-16 传递，实测显示“扬声器 (Realtek(R) Audio)”正常。
- 原生引擎 `seekable=true`，seek 使用 `drflac_seek_to_pcm_frame` / `mp3dec_ex_seek` / WAV 偏移，并重置环形缓冲；实测 96k/24 seek 到 800ms 后时钟约 1070ms（含缓冲）。
- 逐曲采样率切换：同一个 `WasapiExclusiveEngine` 播放 96k 后重开 44.1k，协商采样率分别保持 96000 / 44100；0.3.121 修正“切换设备后连续本地曲目仍复用旧端点”的问题，设备变更会重建原生引擎。
- 安装包 0.3.121：166,422,987 字节；全量测试 **85 项通过 / 0 失败 / 1 项跳过**（原生相关 7 项）。
- 默认后端仍为 LibVLC；原生后端需在设置里主动选择。

仍未完成：服务器 HTTP 流原生整数解码、ALAC/AAC/Opus、无缝播放、ASIO、原生 DSD/DoP、DAC 端 loopback/ADC 验证、8 小时 soak、DLL 签名。

### 0.3.122：服务器歌曲走原生整数解码（整轨缓冲）

- 原生后端现在接受 HTTP(S) URL：把服务器原始流完整下载到临时文件（上限 1 GiB），按魔数识别 FLAC/MP3/WAV，再交给原生整数解码与独占输出。
- `Desk` 对 Subsonic 服务器歌曲在 WASAPI 后端下优先走原生路径；下载/格式/独占失败会明确提示并回退 LibVLC。
- 临时文件在下一首/关闭时删除；服务器歌曲因此也支持 seek（因为已是本地临时文件）。
- 测试：本地 HttpServer 提供 FLAC，`WasapiServerTest` 与 `WasapiDeskTest` 均验证 `engine=wasapi-exclusive`、长度 1500ms、时钟推进；全量 **87 项通过 / 0 失败 / 1 项跳过**。
- 这是“整轨缓冲”而非真正边下边播：开始播放前需等下载完成，长曲/慢网会有等待；真流式是下一阶段。
- 5 分钟 96k/24 原生 soak（`AURORA_SOAK=1`，手动）：28,800,000 帧全部播放，**0 欠载**，1 次 late event（300.3 秒）。

### 0.3.123：服务器歌曲真流式（边下边播）

- 0.3.122 的“整轨下载完再播”已被替换：Kotlin 用 `HttpClient` 读取响应流，64 KiB 分块写入 DLL 的压缩输入缓冲；DLL 用 `dr_flac` / `minimp3_ex` 的回调按需读取，FLAC/MP3/WAV 头一到就打开独占设备并开始播放，剩余字节继续下载。
- 新增 `aa_stream_input_begin/feed/end/abort` 与 `aa_open_encoded_stream`；解码器输入缓冲上限 512 MiB，满时由 Kotlin 背压等待。
- 真流式证据：测试服务器先只发 FLAC 前半段并阻塞后半段，`WasapiExclusiveEngine.play()` 已返回 `PLAYING`，且长度从 FLAC 头读到 1500 ms；随后放行后半段，播放到 `ENDED`。
- 远程流不 seek；FLAC/WAV 长度已知，MP3 流长度可能为 0（不扫描全流）。服务器曲目不再落临时文件。
- 全量测试 **89 项通过 / 0 失败 / 2 项跳过**；其中 `WasapiServerTest` 2 项（真流式 + 完整流）、`WasapiDeskTest` 2 项（本地 + Subsonic 服务器路由）。
- 安装包 0.3.123：166,443,311 字节；DLL 904,422 字节；已安装并启动。
- 仍未完成：ALAC/AAC/Opus 原生解码、gapless、ASIO、DSD/DoP、DAC loopback、8 小时 soak、DLL 签名。

### 0.3.124：同格式本地曲目 gapless

- DLL 新增 `aa_set_next_file`、`aa_track_serial`、`aa_track_played`：feeder 在当前文件 EOF 时打开下一文件；只有采样率/声道/位深/浮点格式完全一致才切换，否则正常结束并交给应用重开设备。
- 切换点用 `framesWritten` 作为环形缓冲内的精确边界；音频线程到达边界后才把 `trackStartFrame` 推到下一首，并递增 `trackSerial`，因此曲目时钟能正确归零。
- Desk 在原生播放成功后预置下一首本地文件；`tick` 检测 `trackSerial` 变化后直接推进队列/历史/封面，不重开设备。
- 实测：两首 44.1k/16 FLAC 连续播放，`serial=1`、总播放 132,300 帧（2×66,150）、第二首时钟 66,150 帧、**0 欠载**；Desk 测试 `index=1 position=33`，引擎保持 `wasapi-exclusive`。
- 限制：仅本地文件、同 source 格式；不同采样率/格式仍有正常间隙；服务器流不参与 gapless；无交叉淡化。
- 全量测试 **91 项通过 / 0 失败 / 2 项跳过**；安装包 0.3.124：166,448,857 字节；DLL 908,895 字节；已安装并启动。
- 仍未完成：ALAC/AAC/Opus、ASIO、DSD/DoP、DAC loopback、8 小时 soak、DLL 签名。

### 0.3.125：本地 Ogg Opus 原生解码

- 静态链接 **libopus 1.5.2**（BSD-3-Clause）进 `aurora_audio.dll`，新增最小 Ogg 分页/OpusHead/OpusTags 解析器；支持本地 `.opus` / `.ogg`（仅 Opus，Vorbis 会明确失败并回退）。
- 输出 48 kHz / 16-bit 整数 PCM；`totalFrames` 取自 Ogg 末页 granule 减去 pre-skip，播放时做 pre-skip 与 end-trim。
- Opus 为有损格式，不作为位完美宣称；本地播放/seek 走原生独占。
- 实测：1.5 秒 48k/16 Opus，播放 71,688 / 72,000 帧（末包 padding 差异），**0 欠载**；`OPUS: rate=48000 bits=16 played=71688 total=72000 underruns=0`。
- 同格式 Opus 也满足 gapless 的格式兼容条件；服务器 Opus 仍回退 LibVLC（Ogg 流式解析未接入）。
- DLL 1,184,454 字节；安装包 0.3.125：166,592,602 字节；全量 **92 项通过 / 0 失败 / 2 项跳过**。
- 仍未完成：ALAC/AAC/M4A、ASIO、DSD/DoP、DAC loopback、8 小时 soak、DLL 签名。

### 0.3.126：本地 ALAC / AAC 原生解码

- 构建最小 **FFmpeg 7.1.1**（LGPL-2.1+）：只启用 `alac`/`aac` 解码器、`mov`/`aac` demuxer、`aac` parser、`file` 协议，关闭网络/x86 asm/程序/文档；`libavformat/libavcodec/libavutil` 静态链接进 DLL。
- 本地 `.m4a` / `.aac` / `.alac` / `.mp4` 走 FFmpeg 解码，输出整数 PCM：
  - ALAC 24-bit：`s32p` 高 24 位直接打包，实测解码 PCM 与源 WAV 的 24-bit PCM **FNV-1a 哈希完全一致**（72000 帧，48k/2ch/24）。
  - AAC（`fltp`）：转 16-bit 整数并做容器 end-trim；1.5 秒 48k AAC 播放 72,000/72,000 帧，0 欠载。
- 服务器 ALAC/AAC 仍走 LibVLC（真流式 FFmpeg 自定义 AVIO 未接入）；本地路径支持 seek。
- 许可：FFmpeg LGPL 文本与构建脚本 `native/build-ffmpeg.cmd` 已随源码/安装包提供；无 GPL 组件。
- DLL 8,586,721 字节；安装包 0.3.126：169,474,549 字节；全量 **94 项通过 / 0 失败 / 2 项跳过**。
- 仍未完成：ASIO、DSD/DoP、DAC loopback、8 小时 soak、DLL 签名。

### 0.3.127：DSF → DoP 数据通路

- 新增 DSF 解析：`DSD `/`fmt `/`data` chunk、block 内按声道存储、LSB-first 位序归一化为 MSB-first；DSD64 按 16 个 DSD bit 装进 24-bit PCM carrier，carrier 采样率 = DSD rate / 16。
- DoP marker 按 0x05/0xFA 交替，24-bit 字为 `[DSD byte0][DSD byte1][marker]`；音频线程与 WASAPI 独占链路复用现有整数 PCM 路径。
- 实测 Realtek 默认端点接受 **176,400 Hz / 24-bit** DoP carrier：264,600 帧全部播放，**0 欠载**：

```
DSD DOP: rate=176400 bits=24 played=264600/264600 underruns=0
```

- 限制：只实现 `.dsf`，不解析 DFF；没有 DSD DAC，无法证明 DAC 端 DSD 位完美；DoP 仅证明到设备提交层；DSD128/256 carrier 取决于设备是否接受 352.8/705.6 kHz。
- DLL 8,589,883 字节；安装包 0.3.127：169,477,920 字节；全量 **95 项通过 / 0 失败 / 2 项跳过**。
- 仍未完成：ASIO、DFF、DAC 端 DSD/DoP 验证、DAC loopback、8 小时 soak、DLL 签名。

### 0.3.128：无硬件软件迭代

- **无声测试 sink**：`aa_set_silent(1)` 不打开任何音频端点，按源采样率消费 PCM；Gradle 测试默认 `aurora.audio.silent=1`，不再调用实体音响播放测试信号。
- **有界流式缓冲**：原 512 MiB 增长向量改为 **16 MiB 环形缓冲**，消费后回收、满时背压；测试实测容量 16,777,216 字节，满后返回 0。
- **DFF/DSDIFF**：解析 `FRM8/PROP(FS,CHNL,CMPR)/DSD`，MSB-first、byte-interleaved；DoP 264,600 帧、0 欠载。
- **DSD128/256 DoP 软件层**：352.8/705.6 kHz carrier，silent sink 下 529,200 / 1,058,400 帧、0 欠载；真实设备接受度未验证。
- **HTTP 恢复**：30 s 无进度看门狗；断线后 `Range: bytes=N-` 续传，实测断流后续传至 `ENDED`，无终止错误。
- **随机 seek 压力**：WAV/FLAC/MP3/Opus/ALAC/AAC/DSF/DFF 各 25 次随机 seek，全部稳定。
- **设备掉线错误**：WASAPI `GetBuffer`/`ReleaseBuffer` 失败写入 ERROR，UI 显示播放失败而不是静默继续。
- **ASIO 软件层准备**：按官方 ASIO SDK 2.3 的 GPLv3 选项下载并校验；`asio_probe` 成功枚举到 “Realtek ASIO”，但 **ASIO 输出引擎尚未链接/实现，真实 ASIO 验证未完成**。
- 全量 **100 项通过 / 0 失败 / 2 项跳过**；安装包 0.3.128：169,548,097 字节；便携版 176,427,707 字节；DLL 8,597,943 字节。
- 仍未完成：服务器 ALAC/AAC/Opus/DSD 原生流式、ASIO 输出、热插拔自动恢复、DAC/DSD 硬件验证、8 小时 soak、签名。

### 0.3.130：ASIO 软件层接入

- ASIO SDK 2.3（GPLv3 选项）已编译进 `aurora_audio.dll`；新增 `aa_asio_driver_count/name`、`aa_asio_open_file`，复用原生 ring/feeder/整数解码。
- ASIO 引擎支持 2 声道整数 PCM、按源采样率设置/校验、Double-buffer 回调、暂停/恢复/seek/gapless；源位深高于 ASIO 声道位深时拒绝截断并回退，不做静默降位。
- 设置页新增 ASIO 后端与驱动选择；无驱动/打开失败会明确提示并回退兼容输出。ASIO 不提供端点音量，服务器流暂不支持 ASIO。
- 验证（Realtek ASIO，数字静音文件，无测试音）：
  `ASIO SILENCE: driver=Realtek ASIO played=72000/72000 underruns=0`
- 自动化测试默认 silent，不启动 ASIO；手动测试用 `AURORA_ASIO_TEST=1` 且只播放零样本 WAV。
- 真实专业 ASIO 硬件验证仍未完成；位完美仍未验证。
- 全量测试 **104 项通过 / 0 失败 / 3 项跳过**；安装包 0.3.132：169,765,950 字节；DLL 8,622,102 字节。0.3.131/0.3.132 仅修正 ASIO 许可 NOTICE 并重新打包。

### 0.3.133：服务器 faststart ALAC/AAC 流式

- 新增 FFmpeg 自定义 AVIO（64 KiB 缓冲 + 有界 StreamFeed），本地/服务器共用 FFmpeg 解码器路径。
- `aa_open_encoded_stream` 识别 MP4 `ftyp` 与 ADTS AAC：`moov` 在文件头（faststart）的 M4A 可边下边播；ALAC/AAC 解码为整数 PCM，复用 WASAPI/ASIO 输出。
- 实测服务器：48k/24 ALAC 与 48k/16 AAC 各播完 1500 ms、无流错误。
- 限制：`moov` 在文件尾的 M4A 需要先有完整文件/查找，当前回退 LibVLC；服务器 Opus/DSD 仍未接入原生流式。
- 全量 **105 项通过 / 0 失败 / 3 项跳过**；安装包 0.3.133：169,768,284 字节；便携版 176,679,734 字节；DLL 8,625,472 字节。
- 仍未完成：服务器 Opus/DSD 流式、热插拔自动恢复、动态预缓冲、本地大文件内存、FFmpeg LGPL 可重链接、硬件验证/8 小时 soak/签名。

### 0.3.134：服务器 Ogg Opus 与 DSF→DoP 流式

- 增量 Ogg 分页/包解析（处理跨页 packet、OpusHead/OpusTags、多包队列），libopus 解码；服务器 Opus 播完 1507 ms。
- 增量 DSF 头/分块读取：只在内存保留一个 DSF block（默认 4096 B/声道），LSB→MSB 归一化后装 DoP；服务器 DSF 176.4k/24 播完 1500 ms。
- 仍保持 16 MiB 有界流式缓冲与背压；服务器 Opus 长度未知（Ogg granule 未向前扫描），DSF 长度来自头。
- 全量 **107 项通过 / 0 失败 / 3 项跳过**；安装包 0.3.134：169,776,744 字节；便携版 176,704,590 字节；DLL 8,638,737 字节。
- 仍未完成：服务器 DFF 流式、non-faststart M4A、热插拔自动恢复、动态预缓冲、本地大文件内存、FFmpeg LGPL 可重链接、硬件验证/8 小时 soak/签名。

### 0.3.135：服务器 DFF 与 non-faststart M4A

- DFF/DSDIFF 流式：增量 FRM8/PROP/DSD 解析，byte-interleaved MSB-first 直接装 24-bit DoP；服务器 DFF 176.4k/24 播完 1500 ms。
- non-faststart M4A：直连 FFmpeg 自定义 AVIO 失败时，回退到 **2 GiB 上限的临时文件**，再走本地 FFmpeg 原生解码；播放前会由 Desk 的“正在缓冲服务器歌曲…”提示，临时文件在下一首/关闭时删除。不会把整轨读入 JVM 内存。
- 全量 **109 项通过 / 0 失败 / 3 项跳过**；安装包 0.3.135：169,780,606 字节；便携版 176,710,138 字节；DLL 8,640,273 字节。
- 仍未完成：服务器 ALAC/AAC/Opus/DSD 已覆盖，DFF/DSF/Opus 为流式、non-faststart M4A 为有界临时文件；热插拔自动恢复、动态预缓冲、本地大文件内存、FFmpeg LGPL 可重链接、硬件验证/8 小时 soak/签名仍未完成。

### 0.3.136：动态预缓冲与掉线回退

- 服务器流启动预缓冲从固定 4 KiB 改为**按源采样率至少 1/4 秒 PCM**（不高于设备缓冲），最多等 5 秒；仍受 16 MiB 有界 feed 背压约束。
- 原生输出 `PlaybackState.ERROR`（如 WASAPI 设备掉线）会：记录位置 → 关闭失效原生引擎 → 自动用 LibVLC 兼容输出从原位置继续，并明确提示“已切换到兼容输出（非位完美）”。
- 真机拔插未能自动化验证；测试环境仍为无声 sink。
- 全量 **109 项通过 / 0 失败 / 3 项跳过**；安装包 0.3.136：169,781,660 字节；便携版 176,711,624 字节；DLL 8,640,273 字节。
- 仍未完成：本地大文件内存、FFmpeg LGPL 可重链接、真实热插拔/硬件验证、8 小时 soak、签名。

### 0.3.137：本地文件内存映射

- WAV/FLAC/MP3/Opus/DSF/DFF 的原始文件从 `std::vector` 整份读入改为 **Windows 只读内存映射**（`MappedFile`，失败时回退到读取）。
- 解码器/seek/gapless 仍直接使用映射视图；不再为原始文件额外复制一份堆内存。
- 仍需注意：Opus 会把音频 packet 复制到队列；DSF/DFF 仍把 DSD 数据反交织为 per-channel 缓冲；M4A 走 FFmpeg 自己的 I/O。
- 全量 **109 项通过 / 0 失败 / 3 项跳过**；安装包 0.3.137：169,782,058 字节；便携版 176,711,835 字节；DLL 8,638,873 字节。
- 仍未完成：Opus/DSD 进一步零拷贝、FFmpeg LGPL 可重链接、真实热插拔/硬件验证、8 小时 soak、签名。

### 0.3.138：FFmpeg 共享库（LGPL 可重链接）

- FFmpeg 从静态链接改为 **共享 DLL**：`avutil-59.dll`、`avcodec-61.dll`、`avformat-61.dll` 与 `aurora_audio.dll` 同目录。
- `aurora_audio.dll` 从 8.6 MB 降到 **1,247,366 字节**；FFmpeg DLL 合计约 9.5 MB。
- `NativeAudio` 在加载主 DLL 前，按 `avutil → avcodec → avformat` 顺序显式 `System.load` 同目录 DLL；LGPL 重链接只需替换这些 DLL，不必重编主 DLL。
- 安装包：170,582,219 字节；便携版 175,431,806 字节（比静态版略小/略大取决于压缩）；全量 **109 项通过 / 0 失败 / 3 项跳过**。
- 仍未完成：Opus packet/DSD 反交织零拷贝、最终许可审计、真实热插拔/硬件验证、8 小时 soak、签名。

### 0.3.139：本地 DSD 文件模式

- 本地 DSF/DFF 不再把整轨 DSD 反交织成 per-channel 向量；改为映射文件 + 小 block/交错缓冲（DSF block 默认 4096 B/声道；DFF 8 KiB 交错）。
- 保留 seek：DFF 重新定位到目标 byte offset；DSF 定位到 block 边界 + block 内偏移。
- 本地 DSD 测试：DSF/DFF/DSD128/DSD256 与随机 seek 全部通过。
- 主 DLL 1,247,610 字节；安装包 0.3.139：170,582,432 字节；便携版 175,431,863 字节；全量 **109 项通过 / 0 失败 / 3 项跳过**。
- 仍未完成：Opus packet 队列零拷贝、最终许可审计、真实热插拔/硬件验证、8 小时 soak、签名。

### 0.3.140：本地 Opus 零拷贝 packet 视图

- Ogg Opus 解析不再复制每个音频 packet；只保存映射文件中的 `(offset,length)` 分段，跨页 packet 才用可复用 scratch 拼一次。
- OpusHead/OpusTags 仍复制（很小）；音频包 `opus_decode` 直接读映射视图或 scratch。
- 本地 Opus、服务器 Opus、随机 seek 全部通过；主 DLL 1,249,512 字节。
- 全量 **109 项通过 / 0 失败 / 3 项跳过**；安装包 0.3.140：170,583,621 字节；便携版 175,434,836 字节。
- 本地大文件路径现在：WAV/FLAC/MP3 映射、Opus 映射 packet 视图、DSF/DFF 映射小块、M4A FFmpeg I/O。
- 仍未完成：最终许可审计、真实热插拔/硬件验证、8 小时 soak、签名、1 小时趋势测试。

### 0.3.141：流式缓冲指标与发布校验

- 流式缓冲新增 **高水位** 与 **背压 stall 次数**：`aa_stream_buffer_high_water` / `aa_stream_buffer_stalls`。
- 测试实测：capacity=16,777,216、high=16,777,216、stalls=1。
- 新增 `desktop/packaging/verify_release.py`：校验安装包尺寸/SHA-256、便携版存在、FFmpeg 共享 DLL 哈希、许可证文件。
- 新增 `docs/LICENSES.md`（第三方清单）与 `docs/REPRODUCIBLE.md`（构建顺序、已固定哈希、已知非确定性）。
- 全量 **109 项通过 / 0 失败 / 3 项跳过**；安装包 0.3.141：170,584,939 字节；便携版 175,436,879 字节；主 DLL 1,249,636 字节。
- 发布校验通过：
  `OK version=0.3.141 setup=170584939 sha256=... / FFmpeg hashes / licenses`
- 仍未完成：1 小时内存/句柄趋势、真实热插拔/硬件验证、8 小时 soak、代码签名、最终法律审计。

### 0.3.141 趋势验证（10 分钟无声）

- 5 分钟 96k/24 FLAC 循环 2 次，silent sink，每 30 秒采样 JVM heap / WorkingSet / 句柄：
  - heap 稳定 **14–15 MiB**；
  - WorkingSet 约 **96–110 MiB**，在文件页周期内回落；
  - 句柄 **520 → 505**（未增长）；
  - 全程 **0 欠载**。
- 最终全量测试 **110 项通过 / 0 失败 / 4 项跳过**（新增趋势测试默认跳过）。
- 这不是 1 小时/8 小时 soak；长时间与真实硬件仍待验证。

### 0.3.142：FlexASIO 软件 ASIO 矩阵

- 测试机安装 FlexASIO 1.10b（GPLv3，不随包分发），配置 Windows WASAPI 独占 + Int24。
- 通过 Aurora ASIO 引擎实测 **44.1/48/96/192 kHz**：零样本 WAV、各 1000 ms，全部 **ENDED、0 欠载**。
- Int32 配置也通过独立 C++ 探针；FlexASIO 默认 Float32 会被 Aurora 明确拒绝。
- 补上 `ASIOSTInt32LSB16/18/20/24` 整数容器支持；源位深超过有效位仍拒绝。
- Scream 4.0 虚拟声卡在 Windows 11 驱动签名失败（0x800b0109），未安装设备，不能做 loopback 证据。
- 全量 **111 项通过 / 0 失败 / 5 项跳过**；这不是专业 ASIO 硬件验证。

### 0.3.143/0.3.144：格式/有效位/流式/DoP 位级修复

- WAV 24-valid-in-32：引入 containerBits/sourceContainerBits；24/24、32/24、16→24、24→32 抓取逐字节验证。
- HTTP WAV：跳过 dataOffset，保留头部 dataSize；服务器 WAV 长度 **56 ms → 1500 ms**。
- 16-bit 源：独占候选扩展到 24/32 container，避免设备只支持 24/32 时整轨回退 VLC。
- FFmpeg 浮点：按目标有效位缩放，不再固定 16-bit。
- ASIO：补充 `Int32LSB16/18/20/24`；FlexASIO 44.1/48/96/192 通过。
- DoP：抓取 264600 帧，立体声 marker 一致、0x05/0xFA 逐帧交替；DoP 音量强制 0 dB。
- Gapless：两文件 capture 拼接逐字节相等，无插入静音。
- WASAPI shared 回退（AUTOCONVERTPCM）已加，明确非位完美；真机未验证。
- 全量 **118 项通过 / 0 失败 / 5 项跳过**。
- 0.3.144：shared 初始化缓冲时长改为 0（遵循 Microsoft/mpv shared 语义），DoP 音量强制 0 dB；安装包 170,596,152 字节，便携版 175,453,467 字节。
- 0.3.145：PCM 软件音量（32-bit float + TPDF dither + clamp），100% 逐位一致、0% 静音、50% 24-bit 最大误差 1 LSB；端点音量固定 1.0；ASIO 音量生效；DoP 仍强制 0 dB。
- 0.3.146：FlexASIO 暂停/恢复、seek、gapless、44.1/48/96/192 全部 0 欠载；同一引擎 44.1→96→44.1 重开成功。libsoxr 已构建但未接入。
- 0.3.147：libsoxr HQ 接入“设备不支持源采样率”回退；源率可用时完全绕过；silent 44.1→48 为 72000 帧/0 欠载。DLL 增加 libsoxr.dll，LGPL 共享库。
- 0.3.148：设备率候选按与源率的对数距离排序（优先最近采样率，而不是固定 48k）；主 DLL 1,270,597 字节；安装包 170,772,032 字节，便携版 175,803,019 字节。
- 0.3.149：抽出 `render_device_frames()`，audio_loop 与 manual render 共用；manual render 44.1→48 为 72000 帧/288000 字节/0 欠载；重采样 seek 1.0 s=48000 设备帧，两文件 gapless=96000 帧/serial=1/0 欠载。
- 0.3.150：发布 0.3.149 的最终测试产物（126 项通过）；主 DLL 1,271,368 字节；安装包 170,774,433 字节，便携版 175,807,871 字节。
- 0.3.151：VLC amem 与 native silent capture 在 WAV/FLAC 上 264600 字节逐字节一致；全量 127 项通过/8 跳过；安装包 170,776,110 字节，便携版 175,809,736 字节。
- 0.3.152：Steam Streaming Speakers 真实虚拟端点验证 WASAPI 独占：44.1k/16、96k/24 均 shared=false、0 欠载；全量 129 项通过/10 跳过；安装包 170,777,463 字节，便携版 175,811,242 字节。
- 0.3.153：强制 shared 在真实虚拟端点通过（shared=true、44100 帧、0 欠载），修复 shared 模式必须按 `GetCurrentPadding` 取帧；强制 48k 时 44.1 源经真实 audio_loop+SoXR 输出 48000 帧、0 欠载。全量 131 项通过/12 跳过；主 DLL 1,272,110 字节；安装包 170,778,302 字节，便携版 175,812,657 字节。
- 0.3.154：同一真实虚拟端点通过 pause/seek/gapless：暂停时钟不前进、seek 500 ms、两文件 serial=1、全部 0 欠载；全量 133 项通过/14 跳过；安装包 170,778,550 字节，便携版 175,812,908 字节。
- 0.3.155：DSF→DoP 176.4k/24 在真实虚拟 WASAPI 端点与 FlexASIO 上均 264600/264600 帧、0 欠载；虚拟端 shared=false。全量 135 项通过/16 跳过；安装包 170,779,289 字节，便携版 175,813,664 字节。
- 0.3.156：注入 native ERROR 后 Desk 自动切 LibVLC dummy（engine=libvlc），验证掉线回退逻辑；真实拔插未验证。全量 136 项通过/17 跳过；主 DLL 1,272,170 字节；安装包 170,780,491 字节，便携版 175,815,478 字节。
- 0.3.157：真实虚拟端点 5 分钟连续运行，强制 48k/SoXR，174 次重开、0 欠载；全量 137 项通过/18 跳过；主 DLL 1,272,170 字节；安装包 170,781,781 字节，便携版 175,816,957 字节。
- 0.3.158：HTTP 服务器卡死 35 s，30 s watchdog 关闭 body 后 Range 重连，1499 ms 播完、error=null；修复 watchdog 中断噪声。全量 138 项通过/19 跳过；安装包 170,782,119 字节，便携版 175,817,292 字节。
- 0.3.159：掉线改为第一次原生重开、第二次回退 LibVLC；注入测试两条路径通过，LibVLC 用 dummy。全量 138 项通过/19 跳过；安装包 170,782,716 字节，便携版 175,817,923 字节。
- 0.3.160：真实虚拟端点 30 分钟 soak，强制 48k/SoXR，1039 次重开、0 欠载；全量 138 项通过/19 跳过；安装包 170,782,696 字节，便携版 175,817,928 字节。
- 0.3.161：虚拟端点 DSD128/256 接受矩阵：仅 176.4k 接受，352.8k/705.6k 返回 0x88890008；不冒充 DAC 验证。全量 138 项通过/19 跳过；安装包 170,782,856 字节，便携版 175,818,084 字节。
- 0.3.162：最终收尾版；全量 138 项通过/19 跳过；安装包 170,782,861 字节，便携版 175,818,088 字节。
- 0.3.163：修复真实端点重采样 seek 的 ring 并发与跨文件 SoXR 未 drain 崩溃；真实端点重采样 seek 48000 帧、gapless 96000 帧/serial=1、44.1→96→44.1 切换全部 0 欠载。全量 141 项通过/22 跳过；主 DLL 1,272,682 字节；安装包 170,783,432 字节，便携版 175,819,108 字节。1 小时虚拟端点 soak：2077 次重开、0 欠载。
- 0.3.164：真实 Realtek 3.5mm 端点零样本测试：独占 Start 后驱动不推进，自动 shared 兜底；48k/24、44.1k/16、96k/24 全部 shared=true、0 欠载。全量 142 项通过/23 跳过；主 DLL 1,276,054 字节；安装包 170,787,091 字节，便携版 175,825,423 字节。
- 0.4.0：双引擎正式架构：libmpv 默认（LGPL 固定版本）、自研 C++ 实验性默认关闭、单一活动状态、独立配置、切换恢复、native→libmpv 回退。libmpv 真实 Realtek shared 零样本 1000/1000 ms；全量 152 项通过/27 跳过；主 DLL 1,276,054 字节；安装包 213,532,764 字节，便携版 218,645,701 字节；libmpv DLL 103,027,712 字节。
- 0.4.1：libmpv `ao=pcm` 无设备捕获，16-bit WAV/FLAC 均 264600 字节逐字节等于源 WAV；真实 Realtek shared 可听短音 0.5 s/440 Hz/-34 dBFS、独占零样本 1000 ms 通过（仅提交路径）。全量 154 项通过/27 跳过；安装包 213,536,761 字节，便携版 218,650,234 字节。
- 0.4.2：libmpv PCM 矩阵扩展：24-bit 左对齐 576000 字节、gapless 529200 字节、volume0 全零、44.1→48k 288000 字节；修复 `loadfile append` 在 FILE_LOADED 前的竞态。全量 158 项通过/27 跳过；安装包 213,538,140 字节，便携版 218,651,671 字节。
- 0.4.3：libmpv HTTP PCM 264600 字节逐字节一致；新增测试 DLL WASAPI loopback，虚拟 Steam 端点 48k/float32、440 Hz 能量 518230 vs 1k 0.03。全量 160 项通过/28 跳过；安装包 213,545,358 字节，便携版 218,663,756 字节。
- 0.4.4：ALAC 24/48k、FLAC 96k/24、192k/24 与 WAV 逐字节一致；libmpv 立方音量映射为线性（50% RMS 0.500002），修复切换响度跳变；30 次生命周期无线程泄漏。全量 166 项通过/28 跳过；安装包 213,547,619 字节，便携版 218,666,364 字节。
- 0.4.9：修复 native 暂停切换时 `aa_close` 全局锁 + 无限 join 挂起；关闭改为锁外 join/有限等待，测试类隔离。默认 172 项通过/31 跳过；带切换 172/29；全门控 172/7；安装包 213,553,265 字节，便携版 218,672,647 字节。
- 仍未完成：实体 DAC/DSD 解码、专业 ASIO、8 小时 soak、真实热插拔；Realtek shared 不是位完美。













