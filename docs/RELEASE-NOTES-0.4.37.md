# Aurora Music 0.4.37 发布说明

## 本版重点：DFF 远程 Range seek

原生实验性引擎的远程 DFF 现在使用真 HTTP Range：

- 解析 FRM8/PROP/FS/CHNL；
- 计算目标 DSD 字节偏移；
- Range 读取目标到文件末尾；
- 重写 FRM8 和 DSD chunk 长度；
- 本地播放并用时间基准保持原曲时间/长度。

实测：

```text
STREAM DFF SEEK: target=600 time=630
ranges=[0, 0, 423479]
```

请求从 423479 字节开始，不是整段下载。

## 当前 Range 覆盖

- WAV：真实 Range
- DFF：真实 Range
- 带 SEEKTABLE 的 FLAC：真实 Range
- 无 SEEKTABLE 的 FLAC：整段缓存
- DSF：整段缓存
- Ogg/Opus：整段缓存

## 测试

- 全量：**210 通过 / 0 失败 / 35 跳过**
- DFF/WAV/FLAC Range、服务器流测试通过
- 所有自动化测试无声运行

## 产物

- 安装包：213,737,155 字节
  - SHA-256 `034a95aecd358e56b41a604ae0e3cb5071671699db7c962a53abf4532cfa4657`
- 便携版：218,828,917 字节
  - SHA-256 `3db03c2647cca5728c8157882e24bad01113438cfe346cce9cb726ce33f5f585`
