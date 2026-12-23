# Aurora Music 0.4.16 发布说明

## 本版重点：IMMNotificationClient 事件刷新

- native DLL 注册 `IMMNotificationClient`；
- 设备新增/移除/状态变化/默认设备变化递增 generation；
- 设置页每秒只读 generation，变化时才重新枚举；
- 没有 native DLL 时退回 15 秒轮询；
- 手动刷新按钮保留。

这不是每 15 秒盲目枚举；真实设备事件由 Windows 通知。

## 独占探针结果

新增 `aa_probe_shared_endpoint`：独占播放时在同一端点再打开 shared client，并执行 `Initialize + Start`。

在 Steam 虚拟端点实测：

```
EXCLUSIVE PROBE: state=PLAYING shared=false
EXCLUSIVE PROBE: sharedProbe=0
```

结果：

- native 自报 `shared=false`；
- 第二个 shared client 仍然能 `Initialize + Start`；
- 所以“驱动接受了 exclusive 请求”不等于“端点真的被独占”。

这是**反证**，不是通过。UI 仍标“未验证”；测试是 gated 诊断项，故意保留失败，不包装成通过。

## 测试

- 默认全量：**174 通过 / 0 失败 / 33 跳过**
- DSD 路由测试：通过
- 独占探针：gated，诊断失败
- 全门控此前：172 通过 / 0 失败 / 1 跳过
- 唯一默认跳过：自动可听测试

## 产物

- 安装包：213,569,304 字节
  - SHA-256 `c0fdd2cc4d8bd4be37abb4641b7108239fe248f1285e1a28fb85ac36e2ea275e`
- 便携版：218,692,910 字节
  - SHA-256 `46bb82bfdd0c8fb1a02ca55b15e54c0737b506d63631f1493dff8114667235f1`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 边界

- libmpv 默认；native 实验性
- DFF/DoP 仍需显式路由 native
- 真实 DAC/DSD/ASIO、8 小时、真实热插拔、主观听感仍未验证
- 独占实际绕过仍无 DAC/回环级证明
