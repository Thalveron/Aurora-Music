# Aurora Music 0.4.5 发布说明

## 本版重点

- libmpv 音量立方曲线映射为线性（50% 输出 RMS 0.500002），修复 native↔libmpv 切换响度跳变。
- `loadfile append` 在 FILE_LOADED 前到达的 gapless 竞态修复。
- DFF 解码失败改为可操作错误：明确提示 DFF/DSD 编码不受当前 libmpv 支持，可切换实验性自研引擎。
- 新增 HTTP Range seek、DSF PCM、DSF/DFF 边界测试。

## 非硬件测试结果

### PCM 逐字节

| 源 | 结果 |
|---|---|
| 16-bit WAV | 264600 字节一致 |
| 16-bit FLAC | 264600 字节一致 |
| ALAC 24/48k | 576000 字节一致 |
| FLAC 24/96k | 1152000 字节一致 |
| FLAC 24/192k | 2304000 字节一致 |
| gapless 两首 | 529200 字节一致 |
| volume 0 | 全零 |
| 44.1→48k | 288000 字节/72000 帧 |
| HTTP 流式 | 264600 字节一致 |

### 其他

- WASAPI loopback 虚拟 Steam 端点：48k/float32，440 Hz 能量 518230 vs 1 kHz 0.03
- 30 次 libmpv 生命周期：mpv 线程 0→0
- HTTP Range 206：pause/seek 到 807 ms
- DSF PCM：2,116,868 字节
- DFF：明确报错，不静默改 native

## 测试

- 全量：**169 通过 / 0 失败 / 30 跳过**

## 产物

- 安装包：213,550,302 字节
  - SHA-256 `5bc3b821ef896f9452503cf7107350aa73f03694a91464aa4327fa44f7f981ed`
- 便携版：218,669,473 字节
  - SHA-256 `520c79e647c2b1a25e018b3ffb83b7b1a55feaafa420fada67e50fe2bbc298f0`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 默认引擎

libmpv 仍是默认；新安装/无配置默认 LIBMPV；自研引擎实验性默认关闭。

## 边界

软件/loopback 已证明：

- 16/24-bit、ALAC、96k/192k 解码；
- gapless、线性音量、静音、重采样；
- HTTP 流式/Range seek；
- 共享混音含 libmpv 信号；
- 生命周期无线程泄漏；
- 双引擎互斥/切换/回退。

不能证明：

- DAC 之后模拟输出/房间；
- DAC 端 bit-perfect；
- 实体 DSD DAC；
- 专业 ASIO 硬件；
- 8 小时热稳定/真实拔插；
- 主观听感。
