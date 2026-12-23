# Aurora Music 0.4.13 发布说明

## 本版重点：设备刷新 + 设备掉线修复

### 设备刷新

输出设备下拉旁新增刷新按钮：

- libmpv：重新查询 `audio-device-list`
- native：重新枚举 Windows MMDevice
- 只在点击时枚举，不在后台轮询

### 设备掉线 `0xC0000409`

根因方向：native `aa_simulate_device_loss` 在控制线程写 `std::string error`，音频线程可能同时访问同一 string，属数据竞争。

修复：

- 新增 `simulatedLoss` atomic 标记；
- 注入掉线不再写 `error` 字符串；
- `aa_has_error` / `aa_error` 读取 atomic 标记；
- 设备丢失测试改为回退 libmpv，并已通过。

## 测试

- 全门控（设备刷新、设备掉线、VLC 真实解码、ASIO 数字静音、5 分钟 soak、60 秒趋势、60 秒虚拟 soak、切换、真实 Realtek、libmpv DSD/loopback）：
  **172 通过 / 0 失败 / 1 跳过**
- 唯一跳过：自动可听测试（默认不发声）
- 默认全量：172 通过 / 0 失败 / 31 跳过
- 带切换：172 通过 / 0 失败 / 29 跳过

## 产物

- 安装包：213,558,986 字节
  - SHA-256 `aedc35a35c0322dab6267ba640d562334c1beafc19d0dcd4e0bb35303c1436ff`
- 便携版：218,678,344 字节
  - SHA-256 `ed5e0f0a14dd86b5c2df1f5b7b7940e48a5a12019b7ac7b42506f173a993b0c6`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 边界

- libmpv 默认；native 实验性
- DFF 不受当前 libmpv 构建支持
- 真实 DAC/DSD/ASIO、8 小时、热插拔、主观听感仍未验证
- 测试 JVM 偶发 `GLU32.dll` 退出崩溃日志，Gradle 测试本身成功；与音频路径无关，但仍是测试环境噪声
