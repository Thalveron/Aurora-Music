# Aurora Music 0.4.2 发布说明

## 本版重点：libmpv 无设备 PCM 测试矩阵

libmpv 使用 `ao=pcm` 把解码后的 PCM 写入文件，不打开音频设备。

| 测试 | 结果 |
|---|---|
| 16-bit WAV | 264600 字节逐字节一致 |
| 16-bit FLAC | 264600 字节逐字节一致 |
| 24-bit WAV | 输出 32-bit 容器，24-bit 左对齐，576000 字节逐字节一致 |
| gapless 两首 | 529200 字节直接拼接，逐字节一致 |
| volume 0 | 264600 字节全零 |
| 44.1→48k | 288000 字节 / 72000 帧 |

同时修复了 libmpv `loadfile append` 在 `FILE_LOADED` 前到达的竞态：下一首先挂起，文件加载完成后再 append。gapless PCM 连续重复测试通过。

## 双引擎保持

- libmpv 默认引擎
- 自研 C++ 引擎实验性、默认关闭
- 单一 `activeAudioEngine`
- 独立配置、切换保留位置/队列/音量
- native 失败回退 libmpv
- 新安装默认 libmpv

## 真实端点测试

- libmpv Realtek shared 零样本：1000/1000 ms
- libmpv Realtek shared 可听短音：0.5 s/440 Hz/-34 dBFS/20%，ENDED
- libmpv Realtek 独占零样本：1000/1000 ms（仅提交路径）
- native Realtek 独占不推进；Desk 默认禁止静默降级

## 测试

- 全量：**158 项通过 / 0 失败 / 27 项跳过**
- 门控、真实端点、切换测试分组运行通过
- libmpv PCM 矩阵默认运行，不需要硬件

## 产物

- 安装包：213,538,140 字节
  - SHA-256 `b8265b03ef660b2f57e05e7f5335ce392a7095736adb397e502b3314af7e359c`
- 便携版：218,651,671 字节
  - SHA-256 `5682c070742c920c54d4ebbfa831d90a58da5cf68ff0d23aa94b86ea6d6e6e13`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 软件测试边界

**已由软件证明：**

- libmpv 16/24-bit PCM 解码与源数据一致
- libmpv FLAC 与 WAV 参考一致
- libmpv gapless PCM 直接拼接
- libmpv volume 0 数字静音
- 44.1→48k 输出帧数正确
- native/VLC 16-bit PCM 一致

**仍不能由软件证明：**

- DAC 端位完美/模拟输出
- 实体 DSD DAC 解码
- 专业 ASIO 硬件
- 8 小时热稳定性/真实拔插
- 主观听感
