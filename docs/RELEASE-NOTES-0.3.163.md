# Aurora Music 0.3.163 发布说明

## 产物

- `Aurora-Music-0.3.163-windows-x64-setup.exe`
  - 170,783,432 字节
  - SHA-256 `0a4bb9f569c1a6b98de2fe461fed5901cb2d5235772d2d083721bc1dc2f8b169`
- `Aurora-Music-0.3.163-windows-x64-portable.zip`
  - 175,819,108 字节
  - SHA-256 `67f96e3ce0d515cbaf59aa8dee9e1666f332f6a03f53b9d913d48e1ea0ca41d3`
- `windows-x64.json` 更新清单

## 测试

- 全量：**141 项通过 / 0 失败 / 22 项跳过**
- 默认无声；真实 ASIO/虚拟端点/掉线注入/HTTP 卡死/30 分钟 soak 需显式环境变量。

## 本轮关键修复

### 1. 重采样 seek 的 ring 并发

`render_device_frames()` 读取 ring 时没有持有 `ringMutex`；seek/feeder 重置 ring 会与音频线程并发，真实 audio_loop 下可崩溃。现在渲染路径加锁，真实端点 seek 48000 帧、0 欠载。

### 2. 跨文件 SoXR 崩溃

真实端点重采样 gapless 首次复现 `0xC0000005`；GDB 栈：

```
libsoxr!_soxr_deinterleave_f
soxr_process
feeder_loop_resampled
```

根因：第一个文件 EOF 后没有 drain SoXR 延迟线，直接把新文件喂给同一实例。修复：

- 先 `soxr_process(nullptr, 0, ...)` drain 尾音并写入 ring；
- 再 `soxr_clear`、切换下一首、设置边界；
- gapless 96000 帧、serial=1、0 欠载。

## 验证

- 真实虚拟端点：44.1/16、96/24、强制 shared、强制 48k、pause/seek/gapless、DoP 176.4k；
- 重采样 seek/gapless/采样率切换；
- 30 分钟 SoXR soak：1039 次重开、0 欠载；
- 1 小时 SoXR soak：2077 次重开、0 欠载；
- HTTP 卡死 35 s：30 s watchdog + Range 重连，1499 ms 播完；
- 设备掉线：首次原生重开、第二次 LibVLC dummy 回退；
- VLC/native 16-bit WAV/FLAC 264600 字节逐字节一致；
- 24-bit VLC A/B 未通过（VLC amem 格式），已记录。

## 未验证

- 实体 DAC PCM loopback/位完美；
- 实体 DSD DAC 解码；DSD128/256 虚拟端点返回 0x88890008；
- 专业 ASIO 硬件；
- 真实拔插/驱动重置；
- 8 小时 soak；
- 同设备主观 A/B；
- 24-bit VLC A/B；
- 代码签名与最终法务审计。
