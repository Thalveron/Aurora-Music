# Aurora Music 0.4.27 发布说明

## 本版重点：服务器流截断检测（T-02/03/04 异常矩阵）

修复：

- 截断的服务器 DSF 以前会静默 `ENDED`；
- 截断的服务器 Ogg Opus 以前会静默 `ENDED`；
- 现在 native EOF 校验：
  - 流结束但没有音频帧 → `HTTP stream ended without audio data`；
  - 写入帧数明显少于声明长度 → `HTTP stream ended before its declared length`；
- `streamingError` 现在也会读取 native `aa_error`，错误可操作、可进入自动重试/自动下一首。

新增无声测试：

- 截断服务器 DSF → 明确 ERROR；
- 截断服务器 Ogg Opus → 明确 ERROR；
- HTTP 404 → 明确错误；
- 合法 WAV/DSF/DFF/Opus/faststart M4A 服务器流仍正常。

## 测试

- 全量：**203 通过 / 0 失败 / 34 跳过**
- 服务器流异常矩阵通过
- 所有自动化测试无声运行

## 产物

- 安装包：213,671,200 字节
  - SHA-256 `ccb49e21eeebc487d9fe277d1086b5fdf56557e73784ed9e747d8be7ba42b58f`
- 便携版：218,798,417 字节
  - SHA-256 `73cd2bf6ff0b7dc60a6b969fb8d2fea8f5f2582ba9e9ea6cd8affdbb320b5da8`
