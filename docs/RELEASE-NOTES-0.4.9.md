# Aurora Music 0.4.9 发布说明

## 本版重点：关闭/切换稳定性

修复了 native 引擎在暂停状态切换时可能永久挂起的问题。线程转储显示：

- `Desk.start()` 的协程与测试线程同时调用 native `close`；
- `aa_close()` 持有 DLL 全局控制锁 join 音频线程；
- 驱动的 `GetBuffer/ReleaseBuffer` 可能无限阻塞，导致 join 永不返回。

修复：

1. `aa_close()` 先摘除全局 engine，再在锁外 join。
2. native 线程 join 改为有限等待；等待失败/超时则 detach 并保留 Engine，避免永久冻结 UI。
3. `abortStream()` 对本地文件不再走无意义的网络流 abort。
4. `stop/close/abortStream` 串行化，避免并发进入 native。
5. 暂停/音量切换测试独立为单独 JVM 测试类；`forkEvery=1` 隔离 FFI/WASAPI 全局状态。

这是有界泄漏策略：极端驱动卡死时宁可留下一个 Engine，也不冻结进程。正常测试中关闭会正常 join，PCM 捕获长度恢复。

## 双引擎设置

- 单一“播放引擎”行，左标题、右侧 `libmpv` / `Aurora Native` 下拉
- 默认 libmpv；旧会话无 active 字段也默认 libmpv
- native 配置保留但不自动启用
- 折叠/展开当前引擎设置

## 测试

- 默认全量：**172 通过 / 0 失败 / 31 跳过**
- 带切换门控：**172 通过 / 0 失败 / 29 跳过**
- 全门控矩阵（虚拟端点、FlexASIO、真实 Realtek、libmpv 独占/DSD/loopback、VLC、stall、双引擎切换）：**172 通过 / 0 失败 / 7 跳过**
- 新增：暂停 + 音量 37% 切换保留；旧会话迁移；下拉切换。

## 产物

- 安装包：213,553,265 字节
  - SHA-256 `a5ab2acac0312c6202e60c0ec869a4023777356631e5927228eb6de92e203b32`
- 便携版：218,672,647 字节
  - SHA-256 `235134a87263ae0144f7d24b1cf1265612f0b62d675e2c8db3c4cdcf1eb443cb`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 边界

- 真实 DAC/DSD/ASIO、8 小时、热插拔、位完美、主观听感仍未验证。
- DFF 仍不受当前 libmpv 构建支持，会显示可操作错误。
- 驱动彻底卡死时采用“detach + 有界泄漏”，不声称零泄漏。
