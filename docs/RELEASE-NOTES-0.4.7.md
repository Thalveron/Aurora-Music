# Aurora Music 0.4.7 发布说明

## 本版重点：双引擎手风琴设置

- 两个引擎改为可展开/收起的独立区块。
- 默认展开当前引擎，另一个折叠，只显示“配置保留”。
- 点击标题展开任意一个引擎，另一个自动收起；同一时间只展开一个。
- 切换引擎后自动展开新引擎。
- 折叠状态不修改配置，不改变活动引擎。

## 默认引擎迁移

- 新安装/无 `session.json`：默认 **LIBMPV**。
- 旧会话没有 `activeAudioEngine` 字段时，也默认 **LIBMPV**。
- 旧 WASAPI/ASIO 设置复制进 `native` 配置保留，但不会自动启用。
- 只有用户显式点“启用实验性引擎”才会切到 native。

## 测试

- 全量：**171 通过 / 0 失败 / 30 跳过**
- 新增：
  - 折叠行为：默认 libmpv 展开、native 折叠；点击 native 展开且 libmpv 折叠；再点 libmpv 反向。
  - 旧会话迁移：`{"audioBackend":"ASIO"}` 无 active 字段 → 活动引擎 LIBMPV，native 配置保留。
- 既有 libmpv PCM/HTTP/loopback、native/真实端点、切换/回退测试继续通过。

## 产物

- 安装包：213,557,468 字节
  - SHA-256 `3eb2fab13a1a43c383a25e3f054db1c9819b4e794821502fb42ac34729f38619`
- 便携版：218,676,809 字节
  - SHA-256 `95f41a733990b06369ef42a6a57f1f17d2f9f9509e4be6bc39222ff0a37599f2`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 边界

- libmpv 默认引擎、双引擎互斥、配置隔离、切换恢复保持。
- 真实 DAC/DSD/ASIO、8 小时、热插拔、位完美、主观听感仍未验证。
- DFF 仍不受当前 libmpv 构建支持，会显示可操作错误。
