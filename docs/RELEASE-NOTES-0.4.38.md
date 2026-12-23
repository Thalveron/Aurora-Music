# Aurora Music 0.4.38 发布说明

## 本版重点：DSF 远程 Range seek

原生实验性引擎的远程 DSF 现在使用真 HTTP Range：

- 解析 DSF 头、channel 数、DSD 采样率、blockSize；
- 计算目标 DSD block；
- Range 读取目标 block 到文件末尾；
- 按 blockSize 重组各通道数据；
- 重写 sampleCount、文件长度和 data chunk 长度；
- 本地播放并用时间基准保持原曲时间/长度。

实测：

```text
STREAM DSF SEEK: target=600 time=620
ranges=[0, 0, 417884]
```

请求从 417884 字节开始，不是整段下载。

## 当前 Range 覆盖

- WAV：真实 Range
- DSF：真实 Range
- DFF：真实 Range
- 带 SEEKTABLE 的 FLAC：真实 Range
- 无 SEEKTABLE 的 FLAC：整段缓存
- Ogg/Opus：整段缓存

## 测试

- 全量：**211 通过 / 0 失败 / 35 跳过**
- DSF/DFF/WAV/FLAC Range、服务器流测试通过
- 所有自动化测试无声运行

## 产物

- 安装包：213,740,809 字节
  - SHA-256 `69762829643a4ee8e88c0548dcb84c7f68151d2b9ece278853f23264bf451032`
- 便携版：218,832,431 字节
  - SHA-256 `4161596c3de1f928b970557c432bea3750ac1110bfd0163d364d7e300203a064`
