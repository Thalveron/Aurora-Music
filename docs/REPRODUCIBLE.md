# 可复现构建说明

## 固定版本

- JDK 21（本地 `.devtools/jdk21`）
- Gradle 8.9
- Kotlin 2.1.21 / Compose 1.8.2
- w64devkit 2.11.0 / GCC 16.2.0
- libopus 1.5.2
- FFmpeg 7.1.1（共享库）
- ASIO SDK 2.3（GPLv3）
- LibVLC 3.0.24

## 构建顺序

```text
desktop/native/build-opus.cmd
desktop/native/build-ffmpeg.cmd
desktop/native/build-soxr.cmd
desktop/native/build.cmd
desktop/native/build-asio.cmd
desktop/packaging/package.py
.devtools/make_payload.py
.devtools/portable.py
desktop/packaging/verify_release.py
```

## 已固定

- Opus/FFmpeg/ASIO 源包 SHA-256 在 `dependencies.lock`/`docs/DEPENDENCIES.md`。
- FFmpeg 共享 DLL 的 SHA-256 在 `dependencies.lock`。
- libsoxr 共享 DLL 的 SHA-256 在 `dependencies.lock`。
- 安装包 SHA-256/字节数写入 `windows-x64.json`，`verify_release.py` 校验。
- **便携 ZIP 可 bit-for-bit 复现**：固定 `SOURCE_DATE_EPOCH` 时间戳、排序和文件属性；同一 payload 连续两次构建哈希一致（0.4.32 实测 `0c34827f…`）。

```powershell
$env:SOURCE_DATE_EPOCH="1764374400"
python .devtools/portable.py
```

## 安装包尝试

- 已固定安装包 PE `TimeDateStamp`；
- 同一 payload 连续两次 NSIS 构建仍得到不同 SHA-256；
- 原因包含 Kotlin/JAR 构建产物和 NSIS payload 的非确定性；
- 因此**安装包暂不宣称 bit-for-bit 可复现**。

## 已知非确定性

- FFmpeg/GCC/Kotlin 构建产物可能因构建路径、时间戳、并行顺序产生字节差异。
- Windows PE 时间戳、NSIS 压缩时间戳会使**安装包**不可 bit-for-bit 复现。
- 当前目标是“可重复出包 + portable ZIP 确定性 + 哈希可校验”，安装包/整条构建链不是 bit-for-bit 可复现。
