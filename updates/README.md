# Aurora Music 在线更新清单说明（`updates/`）

本目录集中管理 Aurora Music 各平台客户端的独立在线更新配置。每个平台使用独立的 JSON 清单文件，互不影响发版节奏。

---

## 一、平台清单文件

| 平台 | 清单文件 | 当前状态 | 说明 |
|---|---|---|---|
| Windows | `updates/windows.json` | `enabled: true`（当前版本 `0.4.460`） | 安装包上传 GitHub Releases 后再填写实际下载地址与 SHA-256 |
| macOS | `updates/macos.json` | `enabled: false`（`planned`） | 尚未开发，暂不启用 |
| Android | `updates/android.json` | `enabled: false`（`planned`） | 尚未开发，暂不启用 |
| Android TV | `updates/android-tv.json` | `enabled: false`（`planned`） | 尚未开发，暂不启用 |
| iOS | `updates/ios.json` | `enabled: false`（`planned`） | 尚未开发，暂不启用 |

---

## 二、JSON 字段规范（`schemaVersion: 1`）

### 顶层字段

- `schemaVersion`：清单结构版本号（当前为 `1`）。
- `platform`：平台标识（`windows` / `macos` / `android` / `android-tv` / `ios`）。
- `enabled`：该平台更新通道是否启用；`false` 时客户端视为暂无可用更新。
- `status`：平台状态（`active` / `planned` / `paused`）。
- `version`：最新发布的语义化版本号（如 `0.4.460`），未发布平台留空 `""`。
- `releaseDate`：发布日期（建议 ISO-8601 UTC 格式，如 `2026-12-20T08:00:00Z`）。
- `releaseNotes`：本次更新说明（支持纯文本或简洁 Markdown）。
- `forceUpdate`：是否强制更新开关（`true` 表示低于 `minSupportedVersion` 或旧版必须升级）。
- `minSupportedVersion`：最低允许运行的旧版本号（可选）。

### 检查更新与加速地址（`checkEndpoints`）

- `primary`：官方主清单地址（GitHub Raw）。
- `accelerated`：加速检查更新地址数组（如官网反代或 CDN 镜像地址），客户端可按可用性自动回退。

### 签名验证预留机制（`signature`）

- `algorithm`：签名算法（默认预留 `Ed25519`）。
- `keyId`：发布公钥标识，便于后续公钥轮换。
- `value`：对规范化清单内容的 Base64 / Hex 签名值。
- `required`：是否强制校清单签名（在公钥内置到各端前保持 `false`，启用后客户端须在下载前验签通过）。

### 多架构安装包配置（`packages.<arch>`）

按目标 CPU 架构分键存储（例如 Windows 为 `x64` / `arm64`，macOS 为 `arm64` / `x64` / `universal`，Android / Android TV 为 `arm64-v8a` / `armeabi-v7a` / `universal`，iOS 为 `arm64`）：

- `enabled`：该架构安装包是否已正式上架可下载。
- `installerType`：安装包形态（`nsis-setup-exe` / `dmg` / `apk` / `app-store`）。
- `fileName`：安装包文件名（如 `Aurora-Music-0.4.460-windows-x64-setup.exe`）。
- `downloadUrl`：官方主下载地址（GitHub Releases 真实链接，**严禁填写未发布的虚假地址**）。
- `fallbackUrls`：备用下载地址列表（数组）。
- `acceleratedUrls`：国内/区域加速下载地址列表（数组）。
- `sizeBytes`：安装包精确字节数（整数）。
- `sha256`：安装包 64 位小写 SHA-256 校验值。
- `signature`：预留的单文件独立签名值（可选）。

---

## 三、正式发版流程

1. 在对应平台目录构建并验证安装包，计算精确 `sizeBytes` 与 `sha256`（不得手填估值）。
2. 先将安装包与校验文件上传至 GitHub Releases（使用平台前缀标签，如 `win-v0.4.460`）。
3. 确认下载链接可访问后，再更新对应的 `updates/<platform>.json`：
   - 填写 `version`、`releaseDate`、`releaseNotes`；
   - 填写对应架构的 `fileName`、`downloadUrl`、`fallbackUrls`、`acceleratedUrls`、`sizeBytes`、`sha256`，并将该架构 `enabled` 设为 `true`；
   - 若启用签名验证，补充 `signature.keyId` 与 `signature.value`。
4. 提交并常规推送至 `main` 分支（严禁强制推送）。
