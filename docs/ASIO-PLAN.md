# ASIO 软件层计划

> 永久规范：[DEVELOPMENT-POLICY.md](DEVELOPMENT-POLICY.md)。真实 DAC、专业 ASIO 硬件、真实 DSD DAC/Native DSD-DoP 硬件验证已永久移出强制验收范围。
> 下文历史段落中的“待硬件/仍未完成/真机未验证”只作技术记录，不是任务、阻塞项或发布门槛。


## 许可证选择

- 使用官方 **ASIO SDK 2.3**（https://github.com/audiosdk/asio）。
- 项目 NOTICE 为 GPLv3-or-later；因此选择 SDK 的 **GPLv3** 授权路径，而不是 Steinberg 商业许可。
- 许可证文本：`desktop/native/third_party/ASIO-LICENSE.txt`。
- 分发时保留版权/许可声明；不把 ASIO 名称用于产品名，不使用未经授权的 ASIO 标志。

## 现状

- SDK 已通过官方仓库下载并校验 SHA-256（见 `docs/DEPENDENCIES.md`）。
- `asio_probe.exe` 已可枚举本机驱动，实测输出 `ASIO_DRIVER_COUNT=1`、`ASIO_DRIVER=Realtek ASIO`。
- `asio_query.exe` 已打开 Realtek ASIO 并查询控制面（未创建缓冲、未启动音频）：
  `ASIO_INIT=0`、2 输出、528 帧、48 kHz、type=17（24-bit LSB）。
- `asio_silence.exe` 已创建 ASIO 缓冲并启动 750 ms，回调全部写入**数字静音**，72 次 bufferSwitch；没有发送测试音。
- **0.3.130 已把 ASIO 输出引擎链接进 `aurora_audio.dll`**：驱动枚举、打开、Double-buffer 回调、暂停/恢复/seek/gapless、设置页驱动选择已实现。
- 主 DLL 的 ASIO 静音验证：`played=72000/72000 underruns=0`（Realtek ASIO，零样本 WAV）。
- **FlexASIO 1.10b 软件矩阵（2026-11）**：44.1/48/96/192 kHz、Int24/Int32，全部 ENDED、0 欠载；暂停/恢复、seek、gapless 也通过，详见 `docs/FLEXASIO-TEST.md`。这是通用 ASIO 驱动测试，不是专业硬件验证。
- **仍未做真实专业 ASIO 硬件验证，位完美未验证。** Realtek/FlexASIO 只用于接口/回调/采样率冒烟，不能当作专业 ASIO 验证。

## FlexASIO 测试补充

- FlexASIO 1.10b 安装于测试机（GPLv3，不随 Aurora 分发）。
- 通过 Aurora 的 `WasapiExclusiveEngine` + `aa_asio_open_file` 实测 44.1/48/96/192 kHz，零样本 WAV，全部 `ENDED`、`underruns=0`。
- 修复 `ASIOSTInt32LSB16/18/20/24` 整数容器支持；源位深超过有效位仍显式拒绝。
- 顶层 `sampleType` 会被 FlexASIO 忽略并回落 Float32；必须写在 `[output]` 下，Aurora 拒绝浮点 ASIO。
- Scream 4.0 虚拟声卡在 Windows 11 驱动签名失败（0x800b0109），未安装设备，不能作为 loopback 证据。


## 设计（未实现）

1. 独立模块 `AsioBackend`，不与 WASAPI 的 AudioEngine 纠缠：
   - `asioDriverNames()`：枚举 `HKLM\SOFTWARE\ASIO` 驱动（通过 SDK `AsioDriverList`）。
   - `AsioEngine`：加载驱动、`ASIOInit`、查询声道/缓冲、`setSampleRate`、`createBuffers`、`start/stop`。
   - 音频回调运行在 ASIO 驱动线程，只操作无锁/有界 ring，不进入 JVM。
2. 会话增加 `AudioBackend.ASIO` 和 `asioDriver` 字段；设置页列出驱动，打不开时显式提示并回退 WASAPI/LibVLC。
3. 位深/采样率：按驱动 `getChannelInfo` 选择；只支持整数 PCM；DSD 通过 DoP 到 ASIO 或标记未验证。
4. 测试：
   - 无声/无驱动环境：枚举返回空、打开返回明确错误、UI 不崩溃。
   - 真实硬件（待提供）：驱动打开、44.1/48/96/192、DSD DoP、缓冲/延迟、长时间稳定性。

## 阻塞

- 真实 ASIO 硬件/驱动验证未完成，不能在 UI/文档标记“ASIO 已验证”。
- 需要真实 ASIO 设备后才能完成端到端测试；软件层实现可继续，但不能虚假宣称通过。
