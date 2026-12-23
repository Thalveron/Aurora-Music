# Aurora 音频引擎对标与实测记录

日期：2026-11-27  
原则：保留现有 C++ 原生引擎；不通过 EQ、响度、升频、假位深制造“提升”；所有自动化测试默认无声。

> 永久规范：[DEVELOPMENT-POLICY.md](DEVELOPMENT-POLICY.md)。真实 DAC、专业 ASIO 硬件、真实 DSD DAC/Native DSD-DoP 硬件验证已永久移出强制验收范围。  
> 下文出现的“真机未验证”只是范围外技术记录，不是未完成任务、阻塞项或发布门槛。

## 1. 对标对象

- **Foobar2000**：闭源；只参考其公开文档、输出设置语义和社区可复现的 bit-perfect/ASIO/WASAPI 经验，不假装看过其源码。
- **mpv**：`audio/out/ao_wasapi.c`、`ao_wasapi_utils.c`、`audio/out/buffer.c`。重点：WASAPI 独占/共享、格式协商、事件回调、设备热插拔。
- **LibVLC**：WASAPI/MMDevice 输出模块、音频回调/解码路径；作为兼容回退基准。
- **FFmpeg/Libswresample**：解码、PCM 格式、重采样接口；本项目只用其 ALAC/AAC 解码，不默认重采样。
- **MPD / Linux USB DSD DoP**：DoP 24-bit carrier、marker 0x05/0xFA、MSB 放置与逐帧交替。
- 微软 WASAPI 文档、Steinberg ASIO SDK 2.3。

参考链接：

- https://learn.microsoft.com/windows/win32/coreaudio/exclusive-mode-streams
- https://github.com/mpv-player/mpv/blob/master/audio/out/ao_wasapi.c
- https://github.com/mpv-player/mpv/blob/master/audio/out/ao_wasapi_utils.c
- https://ffmpeg.org/libswresample.html
- https://codegraph.jelmer.uk/mpd/0.24.12-1/src/pcm/Dop.cxx
- https://www.foobar2000.org/
- https://www.steinberg.net/developers/

## 2. 逐项对标

mpv 的 `ao_wasapi_utils.c` 明确把 WASAPI 格式建模为 `bits`（container）与 `used_msb`（valid bits），并用 `pad_lsb = bits - used_msb` 做重排；其格式表包含 `{32,24}`、`{24,24}` 和 `S_DOP {32,24}`。这直接支持了本轮的 container/valid 位修复。mpv 的 shared 路径使用 `GetMixFormat()` 并在 mpv 内转换；本项目的 shared 回退使用 `AUTOCONVERTPCM`，是更轻量但尚未真机验证的替代。

| 领域 | 成熟实现要点 | Aurora 现状 | 差距/本轮动作 |
|---|---|---|---|
| 无损解码 | WAV/FLAC/ALAC 解码后 PCM 必须与源逐位一致 | WAV/FLAC/ALAC 已有 SHA-256 对拍 | 已补 24-valid-in-32 WAV；见 3.1 |
| PCM 有效位深 | 区分 container bits 与 valid bits；左对齐/移位不能丢位 | 原先只有 `bits`，WAV 24-in-32 按 3 字节读，帧数/声道错位 | 已引入 `containerBits`/`sourceContainerBits` 与通用移位；见 3.1/3.4 |
| WASAPI 独占/共享 | 独占优先；设备拒绝时共享回退；共享明确非位完美 | 原先只尝试独占；失败整轨回退 LibVLC | 已增加 WASAPI shared + `AUTOCONVERTPCM` 回退，DoP 禁止共享；真机未验证 |
| ASIO | 能力查询、有效位类型、采样率、双缓冲、掉线 | Int16/24/32；不支持 Int32 有效位容器；ASIO 音量无效 | 已支持 Int32LSB16/18/20/24；FlexASIO 44.1/48/96/192、暂停/恢复、seek、gapless 全部通过；ASIO 音量走软件增益 |
| 重采样 | 仅在设备不支持时使用高质量 SRC；不无条件升频 | 无自定义 SRC；独占失败时 Windows 共享重采样；否则失败回退 | 已接入 **libsoxr 0.1.3（HQ）**：仅当独占设备不支持源采样率时启用，设备支持源率时完全绕过；silent 测试 44.1→48 为 72000 帧/0 欠载；真机未验证 |
| 缓冲/实时线程 | 有界 ring、事件驱动、MMCSS、回调不分配 | 2 秒 ring、MMCSS、事件回调、feed 16 MiB 有界 | 已加高水位/背压指标；无长期优先级反转测试 |
| 音量/增益/削波 | 100% 必须 bit-exact；低音量高精度；DoP 不能衰减 | 端点音量；ASIO 无音量；DoP 可能被端点音量破坏 | 已改为 32-bit float 软件增益 + TPDF dither + clamp；100% 绕过保持逐位一致；DoP 强制 0 dB；ASIO 音量生效 |
| Gapless/采样率切换 | 同格式无缝；不同采样率安全重开 | 同格式预取；不同格式/采样率重开 | 新增 capture 逐位测试：两文件拼接无插入静音；采样率切换仍靠重开 |
| DSD/DoP | 24-bit carrier，marker 在 MSB，逐帧交替，立体声同帧同 marker | 代码符合；但无 DoP 数据测试 | 新增 DoP capture 测试：264600 帧，0x05/0xFA 交替，双声道一致；DAC 未验证 |
| 网络流 | 有界缓存、背压、Range 恢复、预缓冲 | 16 MiB feed、Range/看门狗、动态预缓冲 | 修掉 WAV HTTP 头被当 PCM 读取；服务器 WAV 长度从 56 ms 修正为 1500 ms |
| 设备断连/重连 | 设备通知、停止/重启、资源释放 | 错误→兼容输出续播；无热插拔通知 | 软件回退已有；真机热插拔未验证 |
| 无声测试 | dummy sink + 可观测 PCM | silent sink + capture tap | 新增抓取端，能验证位深/DoP/gapless，不打开实体端点 |

## 3. 本轮发现并修复的真实缺陷

### 3.1 24-valid-in-32 WAV 被按 24-bit packed 读取

原实现把 `wValidBitsPerSample=24` 直接当作源采样宽度：
- `dataSize/(channels*3)` 导致帧数偏大/错位；
- 实际每样本 4 字节，却按 3 字节读取，后续样本整体错位。

修复：
- 增加 `WavInfo.containerBits` 与 `Media.sourceContainerBits`；
- ring/解码/convert 使用 container 字节数，valid bits 单独保留；
- WASAPI 候选格式按 valid bits/container 选择。

测试：`WasapiBitDepthTest`
- 24-in-32 → 32/24 capture 与源逐字节相等；
- 24-in-32 → 24/24 capture 等于源高 24 位；
- 16 → 24 左对齐；
- 24 → 32 左对齐。

### 3.2 HTTP WAV 头被当作 PCM

流式 WAV 解析头部后没有跳过 `data` 偏移，直接读取 feed 开头；同时只 peek 到少量字节时把 `dataSize` 截断。
修复：
- 记录 `WavInfo.dataOffset` 并在流式打开时 `feed_skip_exact`；
- 对流式 WAV 保留头部声明的 dataSize，允许 payload 尚未到达。
测试：`WasapiServerTest.streamsServerWavWithoutHeaderLeak`，长度由 **56 ms** 修正为 **1500 ms**。

### 3.3 16-bit 源只尝试 16-bit 独占格式

原候选只有 `{16,16}`；设备只支持 24/32 时独占失败，整轨回退 VLC。
修复：16-bit 源依次尝试 `{16,16}`、`{24,24}`、`{32,24}`、`{32,32}`；转换采用左对齐/移位。

### 3.4 FFmpeg 浮点解码统一缩放到 16-bit

原代码对 `AV_SAMPLE_FMT_FLT/FLTP` 固定乘 32767，即使目标 `media.bits=24`。
修复：按目标有效位计算 `2^(bits-1)-1`，整数源也支持向左/向右移位。
测试：ALAC 24 与 WAV 源 SHA-256 仍相等。

### 3.5 ASIO Int32 有效位容器不支持

FlexASIO 默认返回 `ASIOSTFloat32LSB`（正确拒绝）；配置 Int24 后发现专业驱动常见的 `Int32LSB16/18/20/24` 也不支持。
修复：接受这些整数容器，按有效位检查源位深，超出仍拒绝；浮点仍拒绝。

### 3.6 DoP 结构验证

用 silent capture 抓取 DSF→DoP：
- 264600 帧；
- 每帧双声道 marker 一致；
- marker 逐帧 0x05/0xFA 交替；
- payload 非空。
没有 DSD DAC，不能证明 DAC 解码正确。

### 3.7 软件音量/增益

- 100%：完全绕过增益，capture 与源逐字节相等；
- 0%：数字静音；
- 50%：32-bit float 乘法 + TPDF dither，24-bit 输出最大误差 1 LSB；
- clamp 到目标有效位，无 boost、无削波；
- DoP 强制 0 dB，不经过音量乘法。
- 端点音量固定 1.0，避免双重衰减；ASIO 也走同一软件增益。

### 3.9 libsoxr 必需重采样

- 只有在 WASAPI 独占不接受源采样率、但接受另一个采样率时才创建 SoXR（HQ）流。
- 设备率候选按与源率的对数距离排序，优先最近采样率（如 192k 优先 176.4k/96k，而不是固定 48k）。
- 源率可用时完全不创建、不经过重采样（位级路径不变）。
- silent 设备率覆盖测试：44.1 kHz/16-bit → 48 kHz，66150 → 72000 帧，0 欠载。
- `audio_loop` 使用的同一 `render_device_frames()` 已通过手动渲染夹具验证：72000 帧、288000 字节、0 欠载。
- 重采样状态下的 seek：目标 1.0 s → 48000 设备帧，结束 72000 设备帧，0 欠载。
- 重采样状态下的 gapless：两文件 96000 设备帧，`trackSerial=1`，0 欠载。
- DoP/DSD 不进入重采样；共享模式仍由 Windows 转换。
- 真机独占的采样率协商/SoXR 输出尚未硬件验证。

### 3.8 ASIO 控制路径

FlexASIO（软件通用 ASIO，非专业硬件）验证：
- 44.1/48/96/192 kHz；
- 暂停时时钟不前进，恢复后正常结束；
- seek 后正常结束；
- 两文件 gapless `trackSerial=1`；
- 全部 0 欠载。
- 同一引擎实例 44.1→96→44.1 重开成功，0 欠载。

### 4. 0.4.0 双引擎

- 默认：libmpv `2026-11-27-git-1eab28e7b5`，官方 C API，LGPL。
- 自研 C++ 引擎保留为实验性，默认关闭。
- 单一 `activeAudioEngine` 枚举，配置独立（mpv/native）。
- libmpv 无声 `ao=null`：1500 ms、ENDED、设备列表、gapless serial=1。
- libmpv `ao=pcm`：16-bit WAV/FLAC 均 264600 字节逐字节等于源 WAV，不打开设备。
- libmpv `ao=pcm` 扩展：24-bit 在 32-bit 容器左对齐逐字节一致；gapless 两首 529200 字节直接拼接；volume0 全零；44.1→48k 288000 字节/72000 帧。
- libmpv HTTP 流式 PCM：264600 字节逐字节等于源。
- libmpv ALAC 24/48k：576000 字节；FLAC 96k/24：1152000 字节；FLAC 192k/24：2304000 字节，均与 WAV 参考逐字节一致。
- libmpv 音量映射：volume=50 线性 RMS 0.500002（修复立方曲线导致的 -18 dB 切换跳变）。
- libmpv 生命周期：30 次创建/播放/关闭，mpv 线程 0→0。
- libmpv DSD：DSF 正常解码 1509 ms；DFF（dsd_msbf）报 `no audio or video data played`，不静默改用 native。
- libmpv DSF `ao=pcm`：2,116,868 字节 PCM；本机 HTTP Range 206 pause/seek 到 807 ms。
- DFF 错误已改为可操作提示，不静默改用 native。
- WASAPI loopback（虚拟 Steam 端点）：48k/float32，440 Hz 能量 518230 vs 1 kHz 0.03，证明共享混音包含 libmpv 输出。
- libmpv 真实 Realtek shared 零样本：1000/1000 ms、error=null。
- native↔libmpv 切换：位置保留、旧引擎关闭、门控测试通过。
- 全量 **195 项通过 / 0 失败 / 34 项跳过**。
- 5 分钟 native soak 96k/24：28,800,000 帧、0 欠载；60 秒趋势 handles 516→508、working 106→98 MiB；60 秒虚拟 soak 35 runs、0 欠载。
- 设备掉线注入仍触发 `0xC0000409`，独立标记，不计入默认通过。
- 未验证：实体 DAC/DSD、专业 ASIO、8 小时、主观 A/B。

## 3.18 真实 Realtek 3.5mm 端点（零样本）

- 端点：`扬声器 (Realtek(R) Audio)`，3.5mm 模拟输出。
- 只送全零 PCM，未播放音乐/测试音。
- 结果：
  - 48k/24：`shared=true`，48000/48000 帧，0 欠载；
  - 44.1k/16：`shared=true`，44100/44100 帧，0 欠载；
  - 96k/24：`shared=true`，96000/96000 帧，0 欠载。
- 独占可初始化、Start 成功，但驱动不推进；应用自动重开为 shared 并提示非位完美。
- 这是真实实体端点，不是虚拟端点；shared 是 Windows 混音路径，不能宣称 bit-perfect。

### 3.17 真实端点重采样 seek/gapless/采样率切换

- 44.1→48，真实虚拟端点：
  - seek 后 48000 设备帧、0 欠载；
  - gapless 两首 96000 设备帧、serial=1、0 欠载；
  - 44.1→96→44.1 切换，各自帧数、0 欠载。
- 修复真实缺陷：
  - `render_device_frames()` 读取 ring 时加 `ringMutex`，避免 seek/feeder 重置并发；
  - 跨文件时先 drain SoXR 延迟线并 `soxr_clear`，再切下一首；否则 `_soxr_deinterleave_f` 崩溃（0xC0000005）。
- 这是真实虚拟端点，不是实体 DAC。

### 3.16 HTTP 卡死 / 超时恢复

- 服务器发送一半后挂起 35 秒；
- 客户端 30 秒无进度 → watchdog 关闭 body；
- feed 线程抛错后带 `Range` 重连；
- 服务器返回剩余字节；
- 实测 `state=ENDED time=1499 error=null`，无终态错误。
- 同时修复 watchdog 线程被中断时打印 `InterruptedException` 的噪声。
- 这是本机 HTTP 模拟，不是公网弱网/丢包矩阵。

### 3.15 真实虚拟端点 1 小时连续运行

- Steam Streaming Speakers + 强制 48k/SoXR，重复播放零样本 44.1k WAV。
- **2077 次重开**，每次 1 s；
- 0 欠载；
- 1 小时不是 8 小时；没有实体 DAC 热/模拟稳定性证据。

### 3.14 设备掉线回退（注入验证）

- 第一次注入 native `ERROR`：Desk 关闭失效引擎并**重新打开原生设备**；silent 测试中恢复为 `wasapi-exclusive`。
- 第二次注入：原生重开次数用尽，切到 LibVLC。
- LibVLC 使用 `--aout=dummy`，不打开实体设备。
- 最终结果：`engine=libvlc`。
- 这是**测试注入**，不是实体拔插/驱动重置；真实热插拔仍未验证。
- 回归测试默认跳过（`AURORA_DEVICE_LOSS_TEST=1`），因为 LibVLC 在完整测试 JVM 中初始化/释放后再次初始化不稳定。

### 3.13 DSD/DoP 真实端点与 ASIO

- 真实虚拟 WASAPI 端点：DSF 2.8224 MHz → DoP 176.4k/24：
  - `shared=false`、264600/264600 帧、0 欠载。
- 同一端点 **拒绝** DSD128/256 的 352.8k/705.6k DoP carrier：`0x88890008`。
  - 说明该端点不支持，不是软件编码失败；DSD128/256 真实 DAC 验证仍缺失。
- FlexASIO（软件通用 ASIO）：
  - 176400 Hz、264600/264600 帧、0 欠载。
- 证明 DoP carrier 能送到真实 WASAPI/ASIO 驱动并被接受；**没有 DSD DAC 解码验证**。

### 3.12 真实 WASAPI 端点（虚拟端点）

- 使用已存在的 Steam Streaming Speakers 虚拟端点，播放零样本 WAV：
  - 44.1k/16：exclusive、shared=false、44100/44100 帧、0 欠载；
  - 96k/24：exclusive、shared=false、96000/96000 帧、0 欠载；
  - 强制 shared：shared=true、44100/44100 帧、0 欠载；
  - 强制 48k：44.1 源经真实 audio_loop + SoXR 输出 48000 帧、0 欠载；
  - pause/seek：暂停时钟不前进，seek 500 ms 后正常结束，0 欠载；
  - gapless：两文件 serial=1、0 欠载。
- shared 修复：audio_loop 原先按整缓冲区调用 `GetBuffer`；shared 必须按 `GetCurrentPadding` 计算可用帧数。
- 这是真实 WASAPI 端点/驱动路径，但不是实体 DAC，也不是 DAC loopback。
- 因端点支持源率，本轮未在该端点上触发 SoXR；重采样仍由 manual render/silent 验证。

### 3.11 VLC / native PCM A/B

- 同文件、S16LE/44.1k/2ch、100% 音量、无实体端点：
  - VLC `--aout=amem` 回调 vs native silent capture；
  - WAV/FLAC 均 **264600 字节逐字节一致**，hash 相同。
- 证明解码/软件 PCM 一致；不证明 DAC 输出或主观听感。
- 详见 `docs/VLC-AB.md`。

### 3.10 共享模式回退

独占被拒后，使用 `AUDCLNT_SHAREMODE_SHARED + AUTOCONVERTPCM + SRC_DEFAULT_QUALITY`，由 Windows 做必要重采样。
- 明确标记为非位完美；
- DoP 禁止共享；
- 真机未验证，不能算通过。

## 4. 受控测试（同源/同格式/同音量/无声）

- 原生 silent sink + capture tap：抓取送到设备前的 PCM/DoP。
- 采样率/格式：44.1/48/96/192，16/24/32 container。
- 音量：100/0/50 抓取（100 逐位一致、0 静音、50 最大 1 LSB）。
- 设备：silent sink（不打开实体端点）。
- 结果：
  - `WasapiBitDepthTest` 4 项通过；
  - `WasapiDopTest` 1 项通过；
  - `WasapiGaplessCaptureTest` 1 项通过（拼接逐字节相等）；
  - 服务器 WAV 1500 ms；
  - libsoxr 44.1→48：66150→72000 帧、0 欠载；
  - audio_loop 同一渲染函数的 manual render 夹具：72000 帧/288000 字节；
  - 重采样 seek/gapless：72000/96000 设备帧、0 欠载；
  - VLC/native WAV/FLAC：264600 字节逐字节一致；
  - 真实 WASAPI 虚拟端点：44.1k/16、96k/24、强制 shared、强制 48k 重采样、pause/seek、gapless 全部 0 欠载；
  - DoP 176.4k/24：虚拟 WASAPI 与 FlexASIO 各 264600 帧、0 欠载；352.8k/705.6k 被虚拟端点拒绝（0x88890008）；
  - 注入设备掉线：第一次原生重开恢复，第二次回退 LibVLC（dummy）；
  - 真实虚拟端点 1 小时：2077 次重开、0 欠载；
  - 真实 Realtek 3.5mm：独占不推进，自动 shared；48/44.1/96 各 0 欠载；
  - 真实端点重采样 seek/gapless/采样率切换：全部 0 欠载；
  - HTTP 卡死 35 s：30 s watchdog + Range 重连，1499 ms 播完、无错误；
  - 全量 **142 项通过 / 0 失败 / 23 项跳过**。

## 5. 尚未解决

1. 无自定义高精度重采样器；仅 Windows 共享 SRC 兜底。
2. libsoxr 已接入为“设备不支持源率时”的必需 SRC；设备支持源率时完全绕过。真机独占协商仍未验证。
3. 软件音量已实现，但低音量/极端素材的主观透明度未做实体设备验证。
3. 无真实 WASAPI 独占/共享、ASIO 专业硬件、DAC/DSD 验证。
4. 无 8 小时/真实设备热插拔。
5. “声音更清晰”不能由软件测试单独证明；本轮只修复可复现的位级/格式/流式缺陷，主观听感仍需同设备对照。
6. shared 回退尚未真机验证；mpv 使用 mix format 自行转换，本项目使用 AUTOCONVERTPCM，若设备拒绝该标志仍会回退 VLC。
7. 未做 VLC vs native 的物理同设备 A/B；本轮只做无端点 PCM A/B（WAV/FLAC 逐字节一致）。

## 6. 结论

本轮把几个会直接造成“某些文件不对劲/不够清晰”的真实缺陷修掉：
- 24-in-32 WAV 错位；
- HTTP WAV 头混入 PCM 且长度错误；
- 16-bit 源独占协商过窄；
- FFmpeg 浮点按 16-bit 缩放；
- ASIO Int32 有效位容器缺失；
- DoP 结构可验证。

这些不是音效，也不改变母带/源文件；仍不宣称达到“极致音质”或硬件位完美。
