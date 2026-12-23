# Aurora Music 0.4.10 发布说明

## 本版重点：剩余测试与关闭稳定性

- 修复 native 暂停切换时 `aa_close` 全局锁 + 无限 join 挂起。
- winpthreads 线程句柄改用 `pthread_gethandle`，有限等待 1.5 s；超时 detach 并保留 Engine，避免永久冻结。
- 本地文件不再调用网络流 `aa_stream_input_abort`。
- `stop/close/abortStream` 串行化。
- 测试类隔离到独立 JVM（`forkEvery=1`）。
- 设备掉线注入测试改为回退 libmpv；该注入仍会触发 `0xC0000409`，作为已知 native 问题保留，未混入默认全量。

## 新增完成的测试

- VLC 真实解码：pauses/seek/advance/resume 通过。
- ASIO 数字静音（FlexASIO）：通过。
- 5 分钟 native soak：96k/24，28,800,000/28,800,000 帧，0 欠载，0 late。
- 60 秒内存/句柄趋势：handles 516→508，working 106→98 MiB，0 欠载。
- 60 秒虚拟端点 soak：35 runs，0 欠载。
- 暂停 + 音量 37% 双引擎切换：通过。
- 旧会话无 activeAudioEngine：默认 libmpv，native 配置保留。

## 测试结果

- 默认全量：**172 通过 / 0 失败 / 31 跳过**
- 带双引擎切换：**172 通过 / 0 失败 / 29 跳过**
- 全门控矩阵（不注入设备掉线）：**172 通过 / 0 失败 / 7 跳过**
- 唯一未通过项：`WasapiDeskTest.nativeDeviceLoss...` 注入后 `0xC0000409`，已独立标记，不计入默认通过。

## 双引擎设置

- 单一“播放引擎”行
- 右侧下拉：`libmpv` / `Aurora Native`
- 默认 libmpv；native 实验性、默认关闭
- 折叠/展开当前引擎设置；切换自动展开
- native 配置独立保留

## 产物

- 安装包：213,553,151 字节
  - SHA-256 `3d6d10b3f656f98b40efffe9d04bd536a43d4011733f00c12c506e4859569672`
- 便携版：218,672,569 字节
  - SHA-256 `b704f69af98381ace82182f7096e4932401d80f86ea05d1b25c5489f94313aa9`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 边界

- 真实 DAC/DSD/ASIO、8 小时、热插拔、位完美、主观听感仍未验证。
- DFF 仍不受当前 libmpv 构建支持。
- 驱动彻底卡死时采用 detach + 有界泄漏；不宣称零泄漏。
