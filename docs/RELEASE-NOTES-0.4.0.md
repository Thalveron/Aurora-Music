# Aurora Music 0.4.0 发布说明

## 双引擎正式架构

- **默认正式引擎：libmpv**
  - 固定版本：`2026-11-27-git-1eab28e7b5`（LGPL 构建）
  - 通过官方 libmpv C API 调用，未修改其音频核心
  - 首次安装/无有效引擎配置时默认启用
- **自研 C++ 引擎：实验性，默认关闭**
  - 保留 WASAPI 独占、ASIO、DoP、SoXR、全部既有成果
  - 设置中独立区域、独立开关、明显实验性标识
- **单一活动状态**：`activeAudioEngine` 枚举，不存在两个独立布尔变量
- 两套引擎拥有独立的 libmpv / native 配置对象；切换不覆盖另一套配置
- 切换时保留歌曲、队列、顺序、位置、音量与暂停状态；旧引擎先关闭
- 未启用引擎不预加载；`Desk.warmUp()` 不再创建任何播放引擎

## libmpv 设置

- 输出模式：共享 / 独占
- 输出设备：来自 libmpv `audio-device-list`
- 采样率策略：auto / 44100 / 48000 / 96000 / 192000
- 音频格式：auto / s16 / s32 / float
- 缓冲策略：低延迟 / 平衡 / 安全
- 无缝播放：`gapless-audio`
- 队列无缝：本地下一首 `loadfile append`，`playlist-pos` 推进串行号

## 自研引擎设置

- WASAPI 独占 / ASIO 软件层
- 设备/驱动选择
- 允许/禁止独占失败后共享
- 位完美、DSD/DoP、ASIO 硬件验证状态如实标记

## 验证

- 全量：**152 项通过 / 0 失败 / 27 项跳过**
- libmpv 无声（ao=null）1500 ms 播放、设备枚举、gapless serial=1
- libmpv 真实 Realtek shared 零样本 1000/1000 ms、0 错误
- libmpv 真实 Realtek shared 可听 0.5 s/440 Hz/-34 dBFS/20%：ENDED/time=500
- libmpv 真实 Realtek 独占零样本：ENDED/time=1000（仅提交路径）
- native↔libmpv 切换保留位置（手动门控测试）
- 真实 Realtek 3.5mm：独占不推进；native 设置默认禁止静默降级，失败回退 libmpv（用户可显式允许 shared）；48/44.1/96 shared 各 0 欠载
- 真实端点重采样 seek/gapless/采样率切换：0 欠载
- 1 小时虚拟端点 SoXR soak：2077 次重开、0 欠载
- 16-bit VLC/native WAV/FLAC 264600 字节逐字节一致

## 产物

- 安装包：213,532,764 字节
  - SHA-256 `7ddc769f4c146a85298d0df33c0d4dff0f9b3918d7aec8beeb6cf3d4291dca04`
- 便携版：218,645,701 字节
  - SHA-256 `2a5a02372f5578eb4f3c80c53cf4ba91f7799d68f65bb8d855b4ac6a8b28dcdf`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 未验证

- 实体 DAC PCM loopback/位完美
- 实体 DSD DAC 解码
- 专业 ASIO 硬件
- 真实拔插/驱动重置
- 8 小时 soak
- 同设备主观 A/B
- 24-bit VLC A/B
- 代码签名/最终法务审计
