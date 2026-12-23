# Aurora Music 0.4.4 发布说明

## 本版重点：libmpv 线性音量映射

libmpv 默认使用立方音量曲线，自研 C++ 引擎是线性。实测：

```
volume=50 → 输出 RMS 比例 0.125093
```

这会导致 native↔libmpv 切换时响度跳变约 -18 dB。

修复：

```
volume=50 → 输出 RMS 比例 0.500002
```

Aurora 的 0–100 音量现在映射到 mpv 的立方音量，使 50% 对应线性 0.5 振幅，与 native 引擎一致；100% 仍逐字节一致，0% 仍全零。

## 新增非硬件测试

### 高采样率 / ALAC

| 源 | 结果 |
|---|---|
| ALAC 24-bit 48k | 576000 字节，逐字节一致 |
| FLAC 24-bit 96k | 1152000 字节，逐字节一致 |
| FLAC 24-bit 192k | 2304000 字节，逐字节一致 |

### 其他

- libmpv HTTP 流式 PCM：264600 字节一致
- WASAPI loopback 虚拟 Steam 端点：48k/float32，440 Hz 能量 518230 vs 1 kHz 0.03
- libmpv 生命周期压力：30 次创建/播放/关闭，mpv 线程 0→0
- 16-bit WAV/FLAC、gapless、volume0、44.1→48k 继续通过
- DSD 边界：DSF 1509 ms 正常；DFF（dsd_msbf）报 `no audio or video data played`，不静默改用 native
- DSF `ao=pcm`：2,116,868 字节 PCM；HTTP Range 206 pause/seek 到 807 ms

## 测试

- 全量：**169 项通过 / 0 失败 / 30 项跳过**

## 产物

- 安装包：213,547,619 字节
  - SHA-256 `6831ca9e85841a99fd26e1afdee9df284eaa7d6c80a28e84c1ecce6c3f01771f`
- 便携版：218,666,364 字节
  - SHA-256 `791a0a44a2564c12396cdac9ee0aa992b820f41a369d0f59d078c010a73f0367`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 边界

软件/loopback 已证明：

- 16/24-bit、ALAC、96k/192k 解码与源一致
- gapless、volume0、volume50 线性增益、重采样帧数
- HTTP 流式、共享混音包含 libmpv 信号
- 生命周期无线程泄漏
- 双引擎互斥/切换/回退/配置隔离

仍不能证明：

- DAC 之后模拟输出/房间/喇叭
- DAC 端 bit-perfect
- 实体 DSD DAC
- 专业 ASIO 硬件
- 8 小时热稳定/真实拔插
- 主观听感
