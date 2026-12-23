# FlexASIO 软件 ASIO 测试记录

## 目的

在没有专业 ASIO 声卡的机器上，验证 Aurora 的 ASIO 主机层能正确处理：

- 驱动枚举/加载；
- 采样率设置；
- Double-buffer 回调；
- 整数 PCM 位深；
- 停止/关闭。

**这不是专业 ASIO 硬件验证。**

## 环境

- Windows 11 26300
- FlexASIO 1.10b（GPLv3，测试机安装，不随 Aurora 分发）
- 官方安装器：`FlexASIO-1.10b.exe`
- 配置：`C:\Users\<user>\FlexASIO.toml`

```toml
backend = "Windows WASAPI"
wasapiExclusiveMode = true
suggestedLatencySeconds = 0.05

[output]
sampleType = "Int24"
```

`sampleType` 必须放在 `[output]` 下；放在顶层会被忽略，FlexASIO 会回落到 Float32，Aurora 会明确拒绝非整数 ASIO 类型。

## 结果

通过 Aurora 的 `WasapiExclusiveEngine` + `aa_asio_open_file`：

```
FLEXASIO rate=44100 state=ENDED time=1000 underruns=0
FLEXASIO rate=48000 state=ENDED time=1000 underruns=0
FLEXASIO rate=96000 state=ENDED time=1000 underruns=0
FLEXASIO rate=192000 state=ENDED time=1000 underruns=0
```

- 零样本 WAV（不发声）；
- 每个采样率 1 秒；
- 全部 ENDED、0 欠载；
- Int32 配置也通过独立 C++ 探针验证 44.1/48/96/192。

测试入口：

```powershell
$env:AURORA_FLEXASIO_TEST="1"
gradle -p desktop test --tests aurora.WasapiFlexAsioTest
```

## 发现并修复

FlexASIO 默认/顶层 `sampleType` 会给出 `ASIOSTFloat32LSB`（type 19）。Aurora 拒绝浮点 ASIO，这是刻意的无静默转换策略。

同时补上 `ASIOSTInt32LSB16/18/20/24` 的整数容器支持；这些在专业 ASIO 驱动中常见。位深仍按“有效位”检查，源位深超过有效位时明确拒绝。

## 限制

- FlexASIO 底层是 WASAPI/PortAudio，不是硬件 ASIO 驱动。
- 不能证明真实 ASIO 声卡的延迟、驱动稳定性、DSD/DoP 或位完美。
- 未做真实设备热插拔/长时间 ASIO soak。

## Scream 虚拟声卡

尝试安装 Scream 4.0（MS-PL）做虚拟输出抓取，Windows 11 驱动签名验证失败：

```
sig: Verifying file against specific (valid) catalog failed.
sig: Error 0x800b0109: A certificate chain processed, but terminated in a root
     certificate which is not trusted by the trust provider.
```

没有安装设备，没有创建设备节点。未关闭 Secure Boot/未开启 test signing；不把这次尝试算作位完美或硬件验证。若后续愿意在测试机开启 test signing/关闭 Secure Boot，可再做 Scream 抓取，但那仍只是虚拟设备证据。
