# libmpv 集成记录（0.4.0）

## 固定版本

- libmpv build: `2026-11-27-git-1eab28e7b5`
- upstream mpv commit: `1eab28e7b5adab874dbe3dc5bb3883ec34be3d94`
- build source: `zhongfly/mpv-winbuild`, LGPL configuration
- archive SHA-256: `a9476cc15ab1b8d486307ba1fd5066a4e44ce40d86a103a51e9c0608f226d2ba`
- `libmpv-2.dll` SHA-256: `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 调用方式

- JNA 直接绑定官方 C API：`mpv_create`、`mpv_set_option_string`、`mpv_initialize`、
  `mpv_command`、`mpv_set_property_string`、`mpv_observe_property`、`mpv_wait_event`、
  `mpv_terminate_destroy`。
- 不修改 libmpv 源码，不复制其音频 DSP。
- 选项：`ao=wasapi`、`audio-exclusive`、`audio-device`、`audio-samplerate`、
  `audio-format`、`audio-buffer`、`demuxer-max-bytes`、`cache-secs`、
  `gapless-audio`、`volume-max=100`；禁用 normalize-downmix、ReplayGain、
  pitch correction。
- 测试静音模式：`ao=null`，不打开实体设备。

## 状态/控制

- 事件线程读取 `time-pos`、`duration`、`pause`、`eof-reached`、`playlist-pos`。
- `play` 使用 `loadfile replace`；`setNext` 用 `loadfile append`；
  `playlist-pos` 变化推进 track serial，Desk 据此推进队列。
- `close` 先 `mpv_wakeup` + `quit`，等事件线程退出后再 destroy，避免
  `mpv_wait_event` 与 destroy 的 use-after-free。

## 已验证

- `ao=null` 无声 WAV：1500/1500 ms、state=ENDED。
- 设备列表：auto + 本机 WASAPI 端点（含 Realtek/Steam/NVIDIA）。
- gapless append：第二首开始、serial=1、PLAYING。
- 真实 Realtek shared 零样本：1000/1000 ms、error=null。
- `ao=pcm` 无设备捕获：16-bit WAV 与 FLAC 均 264600 字节逐字节等于源 WAV。
- 24-bit WAV：32-bit 容器左对齐、576000 字节逐字节一致。
- gapless PCM：两首 529200 字节直接拼接；`loadfile append` 在 FILE_LOADED 前会挂起，加载完成后再 append。
- volume 0：全零；44.1→48k：288000 字节/72000 帧。
- HTTP 流式 PCM：264600 字节逐字节一致。
- WASAPI loopback 虚拟端点：48k/float32，440 Hz 能量远高于 1 kHz。
- ALAC 24/48k、FLAC 96k/24、FLAC 192k/24 均与 WAV 参考逐字节一致。
- 音量：libmpv 立方曲线映射为线性；50% 输出 RMS 0.500002，避免切换响度跳变。
- DSD：DSF 正常解码；DFF（dsd_msbf）在固定构建上报 `no audio or video data played`，作为明确格式限制。
- DSF `ao=pcm` 实际产生 2,116,868 字节 PCM；HTTP Range 206 下 pause/seek 到 807 ms。
- DFF 错误已改为可操作提示（不静默改 native）。
- 真实 Realtek shared 可听短音：0.5 s / 440 Hz / -34 dBFS / 20% 音量，ENDED、time=500 ms；是否听到需用户确认。
- 真实 Realtek 独占零样本：ENDED、time=1000 ms；仅证明 libmpv 提交路径完成，未独立证明驱动真正独占。
- Desk：libmpv 默认、native↔libmpv 切换保留位置、配置隔离。

## 未验证

- 真实 DAC 位完美/loopback。
- 真实 DSD DAC/DoP。
- 专业 ASIO 硬件。
- 8 小时 soak、真实拔插。
- libmpv 独占模式某些驱动的静默回退，尚未逐驱动建立矩阵。
- 不同 DAC 下的主观听感。
