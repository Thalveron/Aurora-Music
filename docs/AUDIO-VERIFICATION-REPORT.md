# libmpv 位完美与 DSD 专项验证报告

日期：2026-11-29  
版本：0.4.21  
范围：libmpv 播放引擎；DSD/DoP 自研引擎；无真实 DAC 硬件

> 永久规范：[DEVELOPMENT-POLICY.md](DEVELOPMENT-POLICY.md)。真实 DAC、专业 ASIO、真实 DSD DAC/Native DSD-DoP 硬件验证已永久移出强制验收范围；本文只保留软件可验证证据与范围外记录。

## 结论摘要

| 项目 | 结果 | 等级 |
|---|---|---|
| 16-bit / 44.1 kHz WAV / FLAC → PCM 字节一致 | 通过 | 软件验证 |
| 24-bit / 48 kHz、96 kHz、192 kHz PCM 对齐 | 通过 | 软件验证 |
| libmpv 实际 `audio-params` / `audio-out-params` | 通过 | 软件验证 |
| 声道 L/R 不交换、不混音 | 通过 | 软件验证 |
| 音量 100 为 unity、`af` 为空 | 通过 | 软件验证 |
| 固定 48 kHz 输出 | 检测为存在重采样 | 数据转换 |
| 共享 WASAPI 输出 | 检测为存在系统混音器转换 | 数据转换 |
| 独占请求的逐位一致性 | 无软件/硬件证据 | 未验证 |
| 真实 DAC / SPDIF 回采 | 未执行 | 真实硬件未验证 |
| DSF 解析与 libmpv DSF→PCM | 通过 | 软件验证 |
| DFF 在 libmpv 中解码 | 明确失败 | 不支持 |
| 自研引擎 DSF DoP 封包 | 264,600 帧逐字节匹配 | 软件验证 |
| 自研引擎 DFF DoP 封包 | 264,600 帧逐字节匹配 | 软件验证 |
| libmpv 原生 DSD/DoP 输出 | 无此已验证能力 | 不可用 |

## 位完美软件验证

### 实际生效配置来源

不是读取设置界面，而是播放时通过 libmpv C API 读取：

- `audio-params/samplerate`
- `audio-params/format`
- `audio-params/channel-count`
- `audio-out-params/samplerate`
- `audio-out-params/format`
- `audio-out-params/channel-count`
- `af`
- `volume`

并用 `ao=pcm` 抓取最终 PCM 输出缓冲区，与已知参考 WAV 数据逐字节比较。

实测：

```text
16-bit:
decodedRate=44100 decodedFormat=s16 decodedChannels=2
outputRate=44100 outputFormat=s16 outputChannels=2
filters="" volume=100.0
PCM bytes = reference bytes
status = SOFTWARE_VERIFIED
```

```text
24-bit:
decodedRate=48000 decodedFormat=s32 decodedChannels=2
outputRate=48000 outputFormat=s32 outputChannels=2
24-bit samples left-aligned in 32-bit container
```

### 已验证条件

- 源 WAV 与 FLAC 解码后的 PCM 长度一致；
- 16-bit PCM 逐字节一致；
- 24-bit 有效位深在 32-bit 容器中左对齐；
- 96 kHz / 192 kHz 高采样率输出一致；
- 独立生成 L=440 Hz / R=880 Hz 的测试文件，输出逐字节一致，证明左右声道未交换、未混音；
- `af` 为空，无 DSP 过滤器；
- volume=100 时 unity；
- 固定 48 kHz 时实际输出 48 kHz，并标记为 `CONVERTED`；
- 共享输出标记为 `CONVERTED`；
- 独占请求无逐字节/DAC 证据时标记为 `UNVERIFIED`。

### 四种状态

| 状态 | 含义 |
|---|---|
| 未验证 | 没有逐字节或设备证据 |
| 软件验证通过 | PCM 字节一致，但不含 DAC 回采 |
| 当前输出存在数据转换 | 共享混音、重采样、格式转换、DSP 或音量非 unity |
| 真实硬件验证通过 | 仅保留给真实 DAC/SPDIF 回采；本机未执行 |

## DSD 验证

### 文件解析

独立 Kotlin 解析器绕过 native 引擎解析：

- DSF：DSD 2.8224 MHz，2 声道，4,233,600 samples，529,200 bytes/channel；块大小 4096；按 DSF 块布局提取并反转 bit。
- DFF：FRM8/DSDIFF，2.8224 MHz，2 声道；按 PROP/FS/CHNL 与 DSD 数据块提取。

### libmpv DSF→PCM

```text
DSD LIBMPV PCM: rate=352800 channels=2 bits=16 data=2116800
```

- libmpv 可以播放 DSF，但输出是 **PCM 352.8 kHz / 16-bit**；
- 不是 DSD 原生输出，也不是 DoP；
- 因此主设置不再展示 DSD 硬件验证状态；高级诊断记录 libmpv 无原生 DSD/DoP，DSF 仅转 PCM。

### libmpv DFF

```text
DSD LIBMPV DFF: state=ERROR
error=libmpv 无法解码此文件（DFF/DSD 编码可能不受支持）；可切换实验性自研引擎
```

DFF 失败是明确的、可操作的错误，不是静默回退。

### 自研引擎 DoP

使用 native `aa_set_silent_capture(24,24)` 在提交层抓取 DoP 载体：

- 帧数：264,600；
- 每帧立体声 6 字节；
- 两声道 marker 一致；
- marker 逐帧 `0x05/0xFA` 交替；
- payload 逐字节等于从 DSF/DFF 独立解析出的 DSD 字节；
- DSF 和 DFF 两个方向均通过。

```text
DSD DSF DOP: frames=264600 expected=264600 markerBad=-1 payloadDiff=-1
DSD DFF DOP: frames=264600 expected=264600 markerBad=-1 payloadDiff=-1
```

这是**提交层 DoP 封包验证**，不是 DSD DAC 模拟输出验证。

## 永久范围外

按 [DEVELOPMENT-POLICY.md](DEVELOPMENT-POLICY.md)：

- 真实 DAC 位完美 / SPDIF / ADC 回采：永久移出强制验收范围；
- 专业 ASIO 声卡/驱动验证：永久移出强制验收范围；
- 真实 DSD DAC / Native DSD-DoP 硬件验证：永久移出强制验收范围；
- 真实 USB DAC 热插拔/热稳定：永久移出强制验收范围。

这些不是未完成项、阻塞项或发布门槛；主设置不展示，高级诊断仅作技术记录。

测试环境说明：

- libmpv 的 `audio-out-params` 在 `ao=pcm` 播放结束后可能不可用；测试使用同配置的 `ao=null` 静音输出读取实际参数，并用 PCM WAV 头/字节核对最终输出；
- 所有自动化测试无声：`ao=null`、`ao=pcm` 或 native silent sink；
- 未安装虚拟驱动、未修改系统安全策略。

## 测试

- 全量：**195 通过 / 0 失败 / 34 跳过**
- 位完美专项：11 项通过
- DSD 专项：6 项通过
- 设置/诊断：6 项通过
- 跳过项为自动可听测试和需要显式门控的诊断测试
