# Aurora Music 0.4.31 发布说明

## 本版重点：远程服务器流 seek

原生实验性引擎的远程流现在支持 seek：

- 首次 seek 时后台把整段流有界下载到临时文件（≤2 GiB）；
- 下载期间不阻塞 UI；
- 下载完成后切到本地文件，再执行真正 seek；
- 临时文件在下一首/关闭时清理；
- 保留流式播放；只有需要 seek 的曲目才整段缓存。

测试：

```text
STREAM MATERIALIZED SEEK: target=750 time=761 state=PLAYING
```

这是 native 实验性引擎的行为；默认 libmpv 仍走自身 HTTP seek。

## 测试

- 全量：**207 通过 / 0 失败 / 35 跳过**
- 远程 seek 测试通过
- 所有自动化测试无声运行

## 边界

- 首次远程 seek 需要下载整段，数据用量高于 Range seek；
- 2 GiB 上限；
- 未改变默认引擎策略；
- 下载失败会回到明确错误状态。

## 产物

- 安装包：213,685,408 字节
  - SHA-256 `59436169a093a7383a14fa6cff6fe89b8ef6e9c25d45a42c4a66d17367589aeb`
- 便携版：218,813,399 字节
  - SHA-256 `a21e6f531730bd0ea5ede4f47a40989e14cc5ff842e7e56110f33671670cfbb1`
