# Aurora Music 0.4.28 发布说明

## 本版重点：P-07 长时间随机 seek 压力

新增可门控静音 soak：

- 8 种格式：WAV/FLAC/MP3/Opus/ALAC/AAC/DSF/DFF；
- 随机 seek；
- 暂停/恢复后 seek；
- 曲目切换；
- 不打开实体设备。

本机执行 **60 秒**：

```text
SEEK SOAK: seconds=60 seeks=769 switches=39
```

支持小时级：

```powershell
$env:AURORA_SEEK_SOAK_SECONDS="3600"
```

小时级未在本轮执行，不作为发布门槛。

## 测试

- 全量：**204 通过 / 0 失败 / 35 跳过**
- 60 秒 seek soak：769 次 seek / 39 次切换通过
- 所有自动化测试无声运行

## 产物

- 安装包：213,672,466 字节
  - SHA-256 `1a11e67c92285639de5a18a3401adfe70d8271bcd948c4e67ea8d16b9a20edfb`
- 便携版：218,799,837 字节
  - SHA-256 `d6029005a1732f3bbac74fc41e2c4db1220f241f82aa2e75b0b5ed3e7fcd43ba`
