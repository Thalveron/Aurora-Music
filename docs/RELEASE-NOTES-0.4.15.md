# Aurora Music 0.4.15 发布说明

## 本版重点：DSD/DFF 显式路由

libmpv 当前不支持 DFF（`dsd_msbf`），DSF 也只是解码成 PCM，不是 DoP passthrough。

新增设置：

- **DSD/DFF 使用 Aurora Native**
- 默认关闭
- 开启后选择 `.dsf` / `.dff` 曲目会切换到实验性 Aurora Native
- `activeAudioEngine` 同步改为 NATIVE，界面显示真实活动引擎
- 不会静默双引擎输出

DSD 路由测试：

```
DSD ROUTE: engine=wasapi-exclusive active=NATIVE playing=true
```

libmpv 本身仍不支持 DFF；这是显式格式路由，不是把 libmpv 说成支持。

## 测试

- 默认全量：**173 通过 / 0 失败 / 32 跳过**
- DSD 路由测试单独通过
- 全门控此前：172 通过 / 0 失败 / 1 跳过
- 唯一跳过：自动可听测试

## 产物

- 安装包：213,563,031 字节
  - SHA-256 `97140c74c4a114d3a254607e9c28d6eb3e7b37ad2da6da3d145fd0c34681b7e5`
- 便携版：218,682,561 字节
  - SHA-256 `69745fa85b5ff6955cfe63e560490e95fa810befcbe3aab0b2be61b936a31b76`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 边界

- 真实 DAC/DSD DAC/专业 ASIO、8 小时、热插拔、主观听感仍未验证
- 独占实际绕过混音器仍未验证
- 设备自动刷新是 15 秒轮询，不是事件驱动
- DFF 自动路由是显式 opt-in，默认仍 libmpv
