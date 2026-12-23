# Aurora Music Windows — 多服务器 / 同步 / 安全 路线图

当前版本：0.3.32（`desktop/VERSION`）
测试：`gradlew test` 44 项通过 / 0 失败

## 已完成

### 多账号核心（0.3.29）
- `Account(address, user, label, enabled)`，`key = 地址#用户名`
- `Desk.connections: Map<String, Subsonic>` 保存所有已启用账号的活跃连接，启动时后台逐个恢复凭据并 ping，**单账号失败互不影响**
- `Desk.apiFor(track)` 按 `track.source` 找对应账号；`Desk.playable(track)` 决定曲目当前是否可播
- 账号列表 UI（服务器页）：启用/停用、测试连接、设为当前、删除（同时删 DPAPI 凭据）
- 远端曲目索引按 `source|fingerprint` 存储，**两台服务器同曲不互相覆盖**

### 账号级收藏隔离（0.3.30）
- `Desk.ownerOf / scopes() / favoritesIn(scope)`
- 收藏页作用域 chips：全部账号 / 本机 / 各账号
- 停用账号只隐藏其条目，`session.favorites` 记录不删

### 能力探测（0.3.31 / 0.3.32）
- `Capabilities(version, openSubsonic, playlistRead, playlistWrite, starWrite, note)`
- `playlistWriteSupported(version, open)`：OpenSubsonic 或 Subsonic ≥ 1.14
- `Subsonic.capabilities()` 探测并缓存；连接账号时写入 `Desk.capabilities[账号key]`
- 账号列表每行显示：`Subsonic 1.16.1 · OpenSubsonic · 歌单读写 · 收藏可写`

### 安全加固（0.3.28）
- 明文 http 仅允许本机/私网（127/10/192.168/172.16-31/169.254/`.local`），公网必须 https
- 下载硬上限 2 GiB；下载路径强制 `parent == 目标目录`（防路径穿越）
- 审计确认已具备：默认 TLS 校验（无 trust-all）、更新清单强制 https + SHA-256 校验、密码 DPAPI 加密且不入 `session.json`、API 错误不含 token/salt、不跟随重定向

## 未完成（下一轮从这里继续）

### 第二阶段剩余：歌单双向同步
1. `PlaylistSync` 数据层
   - 唯一键 `source + playlistId`；本地镜像表存 `session.playlists`（新增字段 `serverId`、`changed`、`updatedAt`、`owner`）
   - 拉取：`getPlaylists` → `getPlaylist(id)` → 映射为 `Track(source=api.source, id=songId)`
   - 写回：`createPlaylist` / `updatePlaylist`（`name`、`songIdToAdd`、`songIndexToRemove`、逐条排序）/ `deletePlaylist`
   - 仅在 `capabilities.playlistWrite` 为真时开放；否则按钮禁用 + 原因提示
2. 冲突检测：服务器 `changed` vs 本地 `updatedAt`，冲突保留双方并提示
3. 防重复写入：单账号单歌单串行（Mutex/`Mutex` per key），失败重试 + 指数退避
4. 关联规则：纯本地歌曲不入同步；有服务器 ID 的下载歌曲才建立关联
5. 测试：用本地假 Subsonic HTTP 端点（参考 `ServerLibraryTest` 的 `HttpServer` 用法）断言请求方法与参数序列

### 第三阶段：协议适配层
- `MusicServer` 接口：`ping` / `capabilities` / `browse` / `search` / `stream` / `download` / 歌单读写 / 收藏读写
- `SubsonicServer` 实现（现有 `Subsonic` 迁移）
- Jellyfin / Emby / Plex 等**占位不实现**，未实测前不得标记兼容
- 服务器类型自动识别：`ping` 返回的 `type`/`version`/`server` 字段 + OpenSubsonic 扩展

## 工程约定
- 版本号每次打包递增 `desktop/VERSION`
- 构建：`powershell -File .devtools\build.ps1 -PwindowsX64 test`
- 打包：`desktop/packaging/package.py`（JAVA_HOME/GRADLE_USER_HOME/MAKENSIS/TEMP 指向 `.devtools`）
- 安装目录：`D:\Aurora-Music`（开始菜单/桌面快捷方式指向 `Aurora Music.exe`）
- 交付前必须跑全量测试 + 实际安装启动验证
