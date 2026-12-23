# Aurora Music Windows — 兼容性测试记录

更新时间：2026-11-25 · 应用版本 0.3.35 · 测试环境 `.devtools/servers/`

## 测试环境

| 组件 | 配置 |
|---|---|
| Docker | Docker Desktop 29.9.3，Compose v5.7.1，WSL2 后端（`docker-desktop` 发行版） |
| 服务器 | Navidrome 0.64.2（镜像 `deluan/navidrome:latest`）× 3 |
| 端口 | `aurora-nav-a` 127.0.0.1:4533 · `aurora-nav-b` :4534 · `aurora-nav-c` :4535 |
| 账号 | 三台独立数据库，均为 `123` / `123456`（admin） |
| 音乐 | `.devtools/servers/music/`，3 个自建 WAV（440/523/659 Hz，88/132/176 KB），`:ro` 共享挂载 |
| 启动 / 停止 | `docker compose -p aurora-test up -d` / `down` |
| 网络暴露 | 仅 127.0.0.1，无公网端口 |

## 实测结果（真实服务器，非模拟）

| # | 测试项 | 结论 | 证据 / 备注 |
|---|---|---|---|
| 1 | Subsonic 认证（MD5 token） | ✅ 通过 | 三台 `status=ok` |
| 2 | 协议版本协商 | ✅ 通过 | `version=1.16.1`，`type=navidrome`，`openSubsonic=True` |
| 3 | 服务器版本识别 | ✅ 通过 | `serverVersion=0.64.2 (10114574)` |
| 4 | 曲库读取 `search3` | ✅ 通过 | 三台各返回 3 首 |
| 5 | 歌单读取 `getPlaylists` / `getPlaylist` | ✅ 通过 | 返回歌单与 `entry` 列表 |
| 6 | 多实例隔离 | ✅ 通过 | 三套独立 DB / 账号 / 端口，互不干扰 |
| 7 | 只读共享音乐目录 | ✅ 通过 | 三实例均 `audioCount=3 tracksImported=3` |
| 8 | 错误凭据拒绝 | ✅ 通过 | `error=40 Wrong username or password` |
| 9 | 原始音质串流 `stream` | ✅ 通过 | `HTTP 200`，`audio/x-wav`，**176,444 B** 与源文件一致（未转码） |
| 10 | 建歌单 `createPlaylist` | ✅ 通过 | 生成 id，`songCount` 正确 |
| 11 | 改名 `updatePlaylist(name)` | ✅ 通过 | 再读确认新名称，条目未丢 |
| 12 | 增歌 `songIdToAdd` | ✅ 通过 | 2 → 3 条 |
| 13 | 删歌 `songIndexToRemove` | ✅ 通过 | 删除指定索引，剩余顺序正确 |
| 14 | 删歌单 `deletePlaylist` | ✅ 通过 | `status=ok` |
| 15 | **直接重排（重复 `songId` 数组）** | ❌ **不生效** | 返回 `ok` 但顺序不变（只传 `songId` 数组同样无效）→ 判定 Navidrome 0.64.2 不支持 |
| 16 | **重排兜底（逐条删光再按新序加回）** | ✅ 通过 | `c,a` → 清空 → 按 `a,c` 加回，顺序正确 |

## 由此确定的设计

- `push()` 的顺序同步走**重建路径**：`songIndexToRemove=0` × N → `songIdToAdd` 逐条
- 排序请求需要串行化并合并（N+1 个请求）
- 仅在 `capabilities.playlistWrite == true` 时开放写操作（OpenSubsonic 或 Subsonic ≥ 1.14）
- 纯本地歌曲不参与同步；客户端本地歌单不因服务器不可用而删除

## 未验证（不得标记为兼容）

| 项 | 状态 |
|---|---|
| Gonic / Airsonic-Advanced / Ampache / LMS / Funkwhale | 未起容器，未测试 |
| Jellyfin / Emby / Plex | 未测试，协议适配层未实现 |
| 应用接入三台的融合去重 / 收藏隔离 / 歌单镜像 | 未测试 |
| 断线重连、下载、只读账号权限、超时与恶意响应 | 未测试 |
| 大规模曲库（数千首） | 未测试 |

## 复现方式

```powershell
cd .devtools/servers
docker compose -p aurora-test up -d
# 认证与曲库
# http://127.0.0.1:4533/rest/ping.view?u=123&t=<md5(password+salt)>&s=<salt>&v=1.16.1&c=AuroraTest&f=json
```
