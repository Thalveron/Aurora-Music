# Aurora Music 0.4.1 发布说明

## 本版重点：不依赖硬件的 PCM 验证

libmpv 使用 `ao=pcm` 将解码后的 PCM 写入文件，不打开音频设备，再与源 WAV 逐字节比较。

结果：

```
MPV PCM: source=test-44100-16.wav ... bytes=264600
MPV PCM BITEXACT: source=test-44100-16.wav bytes=264600

MPV PCM: source=test-44100-16.flac ... bytes=264600
MPV PCM BITEXACT: source=test-44100-16.flac bytes=264600
```

- 16-bit WAV：264600 字节逐字节一致
- 16-bit FLAC：解码后 264600 字节逐字节一致
- 没有打开实体设备
- 没有额外增益、重采样、位深转换（该 16-bit 路径）

这说明：**libmpv 默认引擎的解码/PCM 输出在 16-bit 路径上与源数据一致**。仍不能据此证明 DAC 端位完美。

## 双引擎保持

- libmpv 默认引擎
- 自研 C++ 引擎实验性、默认关闭
- 单一 `activeAudioEngine` 状态
- 独立配置、切换保留位置/队列/音量
- native 失败回退 libmpv
- 新安装默认 libmpv

## 其他真实端点测试

- libmpv 真实 Realtek shared 零样本：1000/1000 ms
- libmpv 真实 Realtek shared 可听短音：0.5 s / 440 Hz / -34 dBFS / 20%，ENDED
- libmpv 真实 Realtek 独占零样本：1000/1000 ms（仅提交路径）
- 真实 Realtek 3.5mm native 独占不推进；Desk 默认禁止静默降级

## 测试

- 全量：**154 项通过 / 0 失败 / 27 项跳过**
- 门控批、切换、真实端点、libmpv PCM 分组运行均通过
- libmpv 默认/fresh session 测试通过

## 产物

- 安装包：213,536,761 字节
  - SHA-256 `83e2cfd159899f2bc34496318ed033151c034062749b1ed42592e950ca479db0`
- 便携版：218,650,234 字节
  - SHA-256 `621a8c2f5c4488d06bb550949b951b439e8b9b57d39d0ac5327ba16da7011aa0`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 非硬件测试能证明/不能证明

**能证明：**

- libmpv 解码 PCM 与源 WAV/FLAC 逐字节一致（16-bit）
- native/VLC 16-bit PCM 对拍一致
- 虚拟/真实 WASAPI 端点格式协商、0 欠载
- libmpv 实际设备列表、真实 Realtek shared 可听短音
- 双引擎互斥、配置隔离、切换、回退

**不能证明：**

- DAC 端位完美、模拟输出、喇叭/房间音质
- 实体 DSD DAC 解码
- 专业 ASIO 硬件
- 8 小时热稳定性、真实拔插
- 主观听感
- 24-bit libmpv PCM（`audio-format=s24` 不被该构建接受；未用 s32 强转冒充）
