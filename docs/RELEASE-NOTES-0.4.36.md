# Aurora Music 0.4.36 发布说明

## 本版重点：FLAC SEEKTABLE Range seek

原生实验性引擎的远程 FLAC 现在优先使用真正的 HTTP Range：

- 解析 FLAC `STREAMINFO` 和 `SEEKTABLE`；
- 选择目标时间之前最近的 seekpoint；
- Range 读取该 seekpoint 到文件末尾；
- 重建只含剩余帧的 FLAC，并调整 STREAMINFO 总样本数；
- 本地播放并使用时间基准保持原曲时间/长度。

实测：

```text
STREAM FLAC SEEK: target=750 time=800
ranges=[0, 14838]
```

请求确实从 14838 字节开始，不是整段下载。

## 边界

- **只有带 SEEKTABLE 的 FLAC** 走真实 Range；
- 没有 SEEKTABLE 的 FLAC 仍回退有界整段缓存；
- WAV 已有真实 Range；
- Ogg/DSF/DFF 仍整段缓存。

## 测试

- 全量：**209 通过 / 0 失败 / 35 跳过**
- FLAC/WAV Range、服务器流测试通过
- 所有自动化测试无声运行

## 产物

- 安装包：213,735,479 字节
  - SHA-256 `769cec86d84c72abbf667582ccd8740863629c837eae37508c691d1266e73755`
- 便携版：218,827,282 字节
  - SHA-256 `5de3a674a4473b73c8ad025e582affe767f6d5190bf19fe6865fa0d0d5a9caac`
