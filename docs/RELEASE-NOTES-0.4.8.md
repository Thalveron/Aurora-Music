# Aurora Music 0.4.8 发布说明

## 本版重点：单一“播放引擎”行

设置不再显示两个并列大区块，改为一条 **播放引擎** 行：

- 左侧标题：`播放引擎` / `Playback engine`
- 右侧下拉：`libmpv`、`Aurora Native`
- 右侧箭头：展开/收起当前引擎设置
- 默认：`libmpv`
- 选择 `Aurora Native` 后，设置区切换为自研引擎的完整实验性设置
- 两个引擎配置独立保留，切换不覆盖

`Aurora Native` 是自研 C++ 引擎的英文名；中文设置内仍标注“实验性 C++ 引擎”。

## 默认与迁移

- 新安装/无会话：默认 `libmpv`
- 旧会话没有 `activeAudioEngine`：也默认 `libmpv`
- 旧 WASAPI/ASIO 配置复制到 native 配置保留，不自动启用
- 只有显式选择 `Aurora Native` 才启用自研引擎

## 测试

- 全量：**171 通过 / 0 失败 / 30 跳过**
- 新增/更新：
  - 下拉默认显示 `libmpv`
  - 选择 `Aurora Native` 后切换到自研设置，libmpv 设置隐藏
  - 旧会话迁移默认 libmpv
- 既有 PCM/HTTP/loopback/真实端点/切换/回退测试继续通过

## 产物

- 安装包：213,551,133 字节
  - SHA-256 `37acffc29ce4339c5ed3f49a3eb08ebf15e88322d97df4b0c7257db2d6684917`
- 便携版：218,670,268 字节
  - SHA-256 `c8383c5ddb3bc7449eb34b202ab5518b9ef0abcf259e44076878031c7acc6bef`
- libmpv DLL：103,027,712 字节
  - SHA-256 `829d3598c4aa6d0bf604e126dc14ffa963925a049ee7b019d5185aef1e0bac7c`

## 边界

- libmpv 仍为默认引擎；native 仍为实验性。
- 真实 DAC/DSD/ASIO、8 小时、热插拔、位完美、主观听感仍未验证。
- DFF 仍不受当前 libmpv 构建支持，会显示可操作错误。
