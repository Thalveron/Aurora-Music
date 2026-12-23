# Aurora Music 0.4.14 发布说明

## 本版重点：设备列表自动刷新

- 设置页存活时每 15 秒重新枚举输出设备；
- 手动刷新按钮保留，用于立即刷新；
- libmpv 重新读取 `audio-device-list`；
- native 重新枚举 Windows MMDevice；
- 不打开音频设备，不改变当前播放引擎。

## 说明

这是轮询，不是 Windows 设备通知事件。真正的插拔即时刷新还需要 `IMMNotificationClient`；当前 15 秒粒度足以覆盖 USB DAC/虚拟端点插拔。

## 测试

- UI 测试：4 项通过
- 全门控：172 通过 / 0 失败 / 1 跳过
- 唯一跳过：自动可听测试

## 产物

- 安装包：213,561,021 字节
  - SHA-256 `b8aca72bffded01ea1189f2b6d899790fc9560529c4a80ad948d91136356dbbe`
- 便携版：218,680,409 字节
  - SHA-256 `b4951251a30aa35e59f5026a7b78ddb6158b1eaab4a3b824cbbf251858d0d3d3`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 边界

- libmpv 默认；native 实验性
- DFF 不受当前 libmpv 构建支持
- 真实 DAC/DSD/ASIO、8 小时、热插拔、主观听感仍未验证
