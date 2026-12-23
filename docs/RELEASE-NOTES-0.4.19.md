# Aurora Music 0.4.19 发布说明

## 本版重点：libmpv 位完美与 DSD 专项验证

不是只看设置页选项，而是直接验证 libmpv 实际生效的音频配置与 PCM 输出。

## 位完美

验证方式：

- 读取 libmpv `audio-params` / `audio-out-params` 的采样率、格式、声道数；
- 读取 `af` 与 `volume`；
- 用 `ao=pcm` 抓取最终 PCM；
- 与已知 WAV 参考逐字节比较。

已通过：

- 16-bit / 44.1 kHz WAV、FLAC 解码 PCM 逐字节一致；
- 24-bit / 48 kHz、96 kHz、192 kHz 高采样率 PCM 左对齐；
- 独立生成 L=440 Hz / R=880 Hz 测试文件，左右声道逐字节一致；
- volume=100 为 unity，`af` 为空；
- 固定 48 kHz 检测为重采样；
- 共享 WASAPI 检测为混音器转换。

状态分为：

- 未验证
- 软件验证通过
- 当前输出存在数据转换
- 真实硬件验证通过

没有真实 DAC 回采，所以不会显示“真实硬件验证通过”。

## DSD

- DSF/DFF 由独立解析器验证，不依赖 native 引擎；
- libmpv DSF→PCM 实测为 352.8 kHz / 16-bit；
- libmpv DFF 明确报错，不静默回退；
- 自研引擎 DSF/DFF DoP 各 264,600 帧，marker 0x05/0xFA 和 payload 逐字节匹配源 DSD；
- libmpv 原生 DSD/DoP 输出仍为不可用，界面如实显示。

## 测试

- 全量：**193 通过 / 0 失败 / 34 跳过**
- 位完美专项：11 项通过
- DSD 专项：6 项通过
- 设置页：5 项通过

所有自动化测试无声运行。

## 产物

- 安装包：213,600,026 字节
  - SHA-256 `12bf0aa530302fa5d4a5c1ae049140c30904ebb09c438dbae8b08fce05d7ad0a`
- 便携版：218,726,352 字节
  - SHA-256 `ab4b1fbbcabc5d8598fe12c0fa6d1f7a9a9e481eb54b979af771761f8a4680df`

## 边界

- 真实 DAC / SPDIF / 模拟回采未验证
- 真实 DSD DAC / DSD128/256 未验证
- 专业 ASIO 硬件未验证
- 8 小时长跑、真实拔插、主观听感未验证
- libmpv 仍不支持 DFF/DoP 直通，只能路由 native
