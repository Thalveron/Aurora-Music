# Aurora 音频引擎最终审计（软件侧）

日期：2026-11-29  
版本：0.4.38  
永久规范：[DEVELOPMENT-POLICY.md](DEVELOPMENT-POLICY.md)

## 范围声明

真实 DAC 位完美、专业 ASIO 声卡、真实 DSD DAC、Native DSD/DoP 硬件验证已永久移出强制验收范围。  
本审计不再把这些项目列为“未完成”“阻塞”或“发布门槛”。

## 1. 证据等级

1. **软件 capture**：证明提交到设备前的 PCM/DoP 字节；
2. **虚拟端点/软件 ASIO**：真实 Windows 音频路径，但不是实体 DAC；
3. **实体硬件**：范围外，不作为强制验收。

任何“位完美到 DAC”“DSD DAC 正确”的说法都不能用第 1/2 类证据冒充第 3 类。

## 2. 已实现并验证（软件）

| 项目 | 证据 |
|---|---|
| 无损解码 | FLAC/ALAC 与 WAV 源一致；24-in-32 逐字节正确 |
| 本地流式解码 | FLAC/MP3 使用文件回调，不映射完整文件；seek/gapless 保持 |
| PCM valid bits | 16→24、24→32 左对齐；FFmpeg 浮点按目标位深缩放 |
| libmpv 位完美软件验证 | 读取 audio-params/out-params；16/24-bit PCM 与参考逐字节一致 |
| 声道/音量/DSP | L/R 独立信号不交换；volume=100 unity；af 为空 |
| 重采样检测 | 固定 48k 实际 48k；状态标记为 CONVERTED |
| 共享/独占状态 | 共享为 CONVERTED；无逐字节证据的独占为 UNVERIFIED |
| WASAPI | 独占/共享、设备枚举、采样率切换、libsoxr 重采样 |
| ASIO 软件层 | FlexASIO 控制面/多采样率/暂停/seek/gapless；软件验证 |
| DSD/DoP | DSF/DFF 解析；libmpv DSF→PCM 352.8k；DFF 明确失败；native DoP payload/marker 逐字节 |
| Gapless | 同格式拼接无插入静音；真实虚拟端点 0 欠载 |
| 网络 | Subsonic 流、faststart、Opus、DSF/DFF、Range 续传、watchdog |
| 设备掉线 | 注入 ERROR → native 重开/libmpv 回退；真实拔插范围外 |
| 静音测试 | silent sink / ao=null / ao=pcm；不打开实体输出 |
| 双引擎 | libmpv 默认；native 实验性；单一活动状态；配置隔离 |
| UI | 高级诊断；硬件信息移出主设置 |
| 发布 | 安装包/便携版/FFmpeg DLL/许可证校验 |

## 3. 软件长测

- 30 分钟虚拟端点 soak：1039 次重开、0 欠载；
- 1 小时虚拟端点 soak：2077 次重开、0 欠载；
- 10 分钟趋势：heap 14–15 MiB、WorkingSet 96–110 MiB、句柄 520→505、0 欠载；
- 8 小时不是强制发布门槛；作为稳定性参考，可继续在软件层运行。

## 4. 永久范围外

- 实体 DAC PCM loopback/ADC、位完美；
- 实体 DSD DAC 对 DoP 的解码；
- 专业 ASIO 声卡/驱动、真实延迟；
- 真实 USB DAC 热插拔/热稳定；
- 同设备主观 A/B。

这些不再属于未完成任务。记录保留在高级诊断页。

## 5. 仍待完成的软件项

- 服务器流式解码/缓冲策略继续优化（T-02..T-05）；
- 本地大文件流式解码降低内存（T-08）；
- 长跑指标与 seek 压力扩展（T-09/P-07）；
- 网络错误 UI/重试策略（T-07/P-08）；
- 构建可复现、FFmpeg/ASIO 最终合规（T-10/P-09/P-10）。

## 6. 结论

软件侧音频路径已达到“可重复、可抓取、可对拍”的工程状态。  
全量测试：**211 项通过 / 0 失败 / 35 项跳过**。

不宣称实体硬件位完美或 DSD DAC 验证；这不再是项目未完成项。
