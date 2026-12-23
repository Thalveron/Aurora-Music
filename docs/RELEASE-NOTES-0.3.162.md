# Aurora Music 0.3.162 发布说明

## 产物

- `Aurora-Music-0.3.162-windows-x64-setup.exe`
  - 170,782,861 字节
  - SHA-256 `243f97b44075ae4c5957b5835a808e3035d767d198c21fd725163c486f9c6242`
- `Aurora-Music-0.3.162-windows-x64-portable.zip`
  - 175,818,088 字节
  - SHA-256 `47ce3d57fb3c222ab52b4e232a65e7ab255e1a8582079ac149191a21bb2ba9dc`
- `windows-x64.json` 更新清单

## 测试

- 全量：**138 项通过 / 0 失败 / 19 项跳过**
- 默认无声；真实 ASIO/虚拟端点/掉线注入/HTTP 卡死/30 分钟 soak 需显式环境变量。

## 本轮/近期关键证据

- 真实虚拟 WASAPI 端点：44.1k/16、96k/24、强制 shared、强制 48k/SoXR、pause/seek/gapless、DoP 176.4k 全部 0 欠载。
- 30 分钟真实虚拟端点 SoXR soak：1039 次重开、0 欠载。
- HTTP 服务器卡死 35 s：30 s watchdog + Range 重连，1499 ms 播完、error=null。
- 设备掉线注入：首次原生重开、第二次回退 LibVLC dummy。
- VLC/native 16-bit WAV/FLAC：264600 字节逐字节一致；24-bit 未通过。
- 修复 shared 模式必须按 `GetCurrentPadding` 取帧的真实缺陷。
- 修复 watchdog 中断噪声。

## 未验证（不得宣称通过）

- 实体 DAC PCM loopback/位完美；
- 实体 DSD DAC 解码；DSD128/256 虚拟端点返回 0x88890008；
- 专业 ASIO 硬件；
- 真实拔插/驱动重置；
- 8 小时 soak；
- 同设备主观 A/B；
- 24-bit VLC A/B；
- 代码签名与最终法务审计。

## 文档

- [最终审计](FINAL-AUDIT.md)
- [对标与实测](AUDIO-ENGINE-BENCHMARK.md)
- [任务清单](TASKS.md)
- [VLC A/B](VLC-AB.md)
- [依赖与许可](LICENSES.md)
