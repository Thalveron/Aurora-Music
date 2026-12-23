# Aurora Music 0.3.164 发布说明

## 产物

- `Aurora-Music-0.3.164-windows-x64-setup.exe`
  - 170,787,091 字节
  - SHA-256 `e3a4009a92b904d44b17862a93ff6f7a9e6097414f74e45bcd4ba2c8adc18e72`
- `Aurora-Music-0.3.164-windows-x64-portable.zip`
  - 175,825,423 字节
  - SHA-256 `4fbf381b9322395dba7758ddbe3925d89351903c779423a9844515b96ab9b841`
- `windows-x64.json` 更新清单

## 本轮真实端点结果

测试端点：`扬声器 (Realtek(R) Audio)`，3.5mm 模拟输出；只送全零 PCM。

| 请求 | 结果 |
|---|---|
| 48k/24 | shared=true，48000/48000 帧，0 欠载 |
| 44.1k/16 | shared=true，44100/44100 帧，0 欠载 |
| 96k/24 | shared=true，96000/96000 帧，0 欠载 |

- 独占可初始化、Start 成功，但 Realtek 驱动不推进事件/缓冲区。
- 应用现在在 250ms 无进度后自动重开为 **shared**，避免“显示播放但没声”。
- shared 是 Windows 混音路径，**不是位完美**；Desk 会提示。

## 修复

- 真实端点重采样 seek 的 ring 并发（`render_device_frames` 加锁）。
- 跨文件 SoXR 未 drain 导致的 `0xC0000005` 崩溃（先 drain、clear、切换）。
- shared 启动时 `toRender=0` 仍调用 `GetBuffer(0)` 的问题。
- Realtek 独占不推进时的 shared 自动兜底。
- 真实端点启动错误现在带 HRESULT，不再只显示 “no engine”。

## 测试

- 全量：**142 项通过 / 0 失败 / 23 项跳过**
- 真实 Realtek 零样本：48/44.1/96 全部 0 欠载
- 1 小时虚拟端点 SoXR soak：2077 次重开、0 欠载
- 真实虚拟端点重采样 seek/gapless/采样率切换：0 欠载
- HTTP 卡死、掉线回退、VLC/native 16-bit A/B 保持

## 未验证

- 实体 DAC PCM loopback/位完美；
- 实体 DSD DAC 解码；
- 专业 ASIO 硬件；
- 真实拔插/驱动重置；
- 8 小时 soak；
- 同设备主观 A/B；
- 24-bit VLC A/B。
