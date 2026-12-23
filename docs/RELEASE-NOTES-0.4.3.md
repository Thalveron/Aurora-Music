# Aurora Music 0.4.3 发布说明

## 本版重点：网络流 + WASAPI loopback

### libmpv HTTP 流式 PCM

libmpv 通过本机 HTTP 播放 WAV，`ao=pcm` 抓取输出：

```
MPV HTTP PCM BITEXACT: 264600 bytes
```

- HTTP 流式路径与源 WAV 逐字节一致
- 不打开音频设备

### WASAPI loopback 抓真实共享混音

libmpv 将 440 Hz 测试音输出到 **Steam Streaming Speakers** 虚拟端点；Aurora 的测试 DLL 用 WASAPI loopback 抓该端点混音：

```
LOOPBACK FORMAT: rate=48000 bits=32 tag=3 ch=2 samples=65472
LOOPBACK METRIC: rms=613.80 e440=518230.35 e1000=0.03
```

- 48k/float32/stereo
- 440 Hz 能量远高于 1 kHz
- 使用虚拟端点，不经过实体扬声器
- 证明共享混音路径确实包含 libmpv 输出

## 已有验证保持

- libmpv `ao=pcm`：16-bit WAV/FLAC 264600 字节逐字节一致
- 24-bit：32-bit 容器左对齐 576000 字节一致
- gapless：529200 字节直接拼接
- volume 0：全零
- 44.1→48k：288000 字节/72000 帧
- 真实 Realtek shared 零样本/可听短音/独占零样本
- native↔libmpv 切换、失败回退、配置隔离
- 1 小时 SoXR soak

## 修复

- `loadfile append` 在 FILE_LOADED 前到达导致 gapless 丢下一首；改为挂起后加载完成再 append。
- 新增测试 DLL `aa_loopback_capture`，不参与正常播放。

## 测试

- 全量：**161 项通过 / 0 失败 / 28 项跳过**
- 网络、PCM、loopback、真实端点、切换分组均通过

## 产物

- 安装包：213,545,358 字节
  - SHA-256 `576d15fa672304452ff394d1baabc469510cec37ffdf84eb52b5cf710165899e`
- 便携版：218,663,756 字节
  - SHA-256 `8f2473f0e5add09887e9af7531b09a8f66e50c9adf87a6d9c6028be8234d6415`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 边界

软件/loopback 已证明：

- libmpv 解码/PCM/重采样/gapless/静音；
- HTTP 流式输出；
- 共享混音包含预期信号；
- 双引擎架构。

不能证明：

- DAC 之后模拟输出、房间/喇叭；
- DAC 端 bit-perfect；
- 实体 DSD DAC；
- 专业 ASIO 硬件；
- 8 小时热稳定/真实拔插；
- 主观听感。
