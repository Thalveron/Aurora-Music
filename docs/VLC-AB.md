# VLC / native PCM A/B 记录

## 条件

- 同一文件：`test-44100-16.wav` / `test-44100-16.flac`
- 同一解码后格式：PCM S16LE，44.1 kHz，立体声
- 同一音量：100%
- 同一“设备”：不使用实体端点
  - native：silent sink + capture tap
  - VLC：`--aout=amem` 回调，不打开音频设备

## 结果

```
VLC A/B: file=test-44100-16.wav native=264600 vlc=264600 nativeSha=1748028893 vlcSha=1748028893
VLC A/B: file=test-44100-16.flac native=264600 vlc=264600 nativeSha=1748028893 vlcSha=1748028893
```

- WAV/FLAC 解码 PCM **逐字节完全一致**；
- 264600 字节 = 1.5 s × 44100 × 2ch × 2B；
- 没有 EQ、响度、升频或音量差异。

测试入口：

```powershell
$env:AURORA_VLC_CAPTURE="1"
$env:AURORA_VLC_DIR="D:\Aurora-Music\vlc"
gradle -p desktop test --tests aurora.VlcDecodeCaptureTest
```

## 限制

- 这是**解码/软件 PCM** A/B，不是 DAC 输出 A/B；
- VLC 走 amem，native 走 silent sink，两者都没有打开实体音频设备；
- 不能证明 DAC/耳放/房间听感，也不能替代真实 loopback；
- 24-bit A/B 未纳入：VLC 1.10b/3.0 的 amem 回调请求 `S32N` 时实际回执呈现 16-bit 排列，无法作为 24-bit 等价证据；需要进一步确认 VLC 回调格式后再测；
- DSD 的 A/B 仍需支持 DSD/DoP 的端点或 DAC。
