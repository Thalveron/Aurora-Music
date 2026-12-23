# Aurora Music「一起听」房间信令与单曲代理服务 (`together-server`)

完全独立、极轻量的 Go 单二进制服务（Alpine 镜像，常驻内存约 **15–35 MB**），用于为 Aurora Music 提供 **公网 + 局域网混合「一起听」房间信令** 与 **游客单曲临时签名代理**。

## 核心特性

- **双身份严格隔离**：
  - **同服登录用户**（校验 Navidrome/Subsonic 凭据，无需管理员权限）：可创建房间，可用「6位邀请码」或「邀请链接」加入，直连自己账号拉流。
  - **公网游客**：禁止创建房间，仅可凭房主邀请链接 Token 加入，可自定义昵称，无法浏览/搜索/枚举曲库，禁止添加歌曲/上传/切电台。
- **实时播放同步（WSS）**：同步 `play`/`pause`/`seek`/`next`/`prev`、当前曲目、待播队列、心跳 RTT 与 `serverNowMs` 校时。
- **动态权限与一键预设**：同服成员与公网游客权限独立开关，支持 `radio`（只听）与 `party`（派对）一键预设。
- **零信任单曲签名代理**：公开网络电台 URL 直连客户端（零带宽占用，含 SSRF 防护）；服务器曲目仅为游客签发绑定「当前房间 + 当前曲目 + 当前切歌代次 + 成员在线」的短效 HMAC 签名流地址，切歌或离房立即失效，非当前曲目一律返回 `403`。

---

## 一键部署指南（复制即用，适合嵌入客户端「一起听 → 部署指南」）

> 前置条件：一台已安装 Docker 与 Docker Compose 的服务器（或 NAS），以及你现有的 Navidrome / Subsonic 地址。

### 第 1 步：拉取配置并生成密钥

```bash
mkdir -p aurora-together && cd aurora-together
# 将本仓库的 together-server/ 目录上传或克隆到此目录后执行：
cp .env.example .env
sed -i "s/replace-with-openssl-rand-hex-32/$(openssl rand -hex 32)/" .env
```

编辑 `.env`，至少修改以下 4 项：
- `SUBSONIC_BASE_URL`：你的 Navidrome 地址（例如 `http://127.0.0.1:4533`）
- `TOGETHER_PUBLIC_URL`：你的公网访问地址（例如 `https://music.example.com/together`）
- `SUBSONIC_GUEST_PROXY_USER` / `SUBSONIC_GUEST_PROXY_PASS`：在 Navidrome 新建一个**普通只读账号**专供游客听当前播放曲目（切勿使用管理员账号）

### 第 2 步：一键启动（默认仅监听 `127.0.0.1:8787`）

```bash
docker compose up -d --build
```

验证服务健康：

```bash
curl -fsS http://127.0.0.1:8787/together/healthz
```

返回 `{"serverNowMs":...,"status":"ok"}` 即部署成功。

---

## 反向代理配置（启用 HTTPS + WSS）

默认仅绑定 `127.0.0.1:8787`，强烈建议通过 Nginx 或 Caddy 反代到 `https://<你的域名>/together`。

### 方案 A：Caddy（自动签发 HTTPS 证书，推荐）

```caddyfile
music.example.com {
    handle /together* {
        reverse_proxy 127.0.0.1:8787
    }
}
```

### 方案 B：Nginx

```nginx
server {
    listen 443 ssl http2;
    server_name music.example.com;

    # ssl_certificate / ssl_certificate_key 省略...

    location /together/ {
        proxy_pass http://127.0.0.1:8787/together/;
        proxy_http_version 1.1;

        # 启用 WebSocket (WSS)
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";

        # 透传真实客户端 IP（用于识别 lan/public 与限流）
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;

        # 音频流代理与长连接超时配置
        proxy_read_timeout 3600s;
        proxy_send_timeout 3600s;
        proxy_buffering off;
    }
}
```

---

## 主要 API 与 WebSocket 协议概览

- `GET  {BASE_PATH}/healthz` — 健康检查与 `serverNowMs`
- `POST {BASE_PATH}/api/rooms` — 创建房间（仅同服登录用户，游客返回 `403`）
- `POST {BASE_PATH}/api/rooms/join` — 加入房间（同服用户支持 6 位邀请码或邀请 Token；游客仅支持邀请 Token；失败触发 IP 限流）
- `GET  {BASE_PATH}/api/rooms/{roomId}` — 获取当前成员视角房间快照（`Authorization: Bearer <sessionToken>`）
- `POST {BASE_PATH}/api/rooms/{roomId}/invite/reset` — 房主重置邀请码与链接（旧码/旧 Token 立即失效）
- `PUT  {BASE_PATH}/api/rooms/{roomId}/permissions` — 房主更新权限开关或切换预设（`radio` / `party`）
- `POST {BASE_PATH}/api/rooms/{roomId}/kick` — 房主踢人
- `POST {BASE_PATH}/api/rooms/{roomId}/transfer-host` — 房主转交（仅可转交给同服成员）
- `POST {BASE_PATH}/api/rooms/{roomId}/leave` — 离开房间
- `DELETE {BASE_PATH}/api/rooms/{roomId}` — 房主解散房间
- `GET  {BASE_PATH}/ws?session=<sessionToken>` — 实时信令 WebSocket（支持 `ping`/`play`/`pause`/`seek`/`next`/`prev`/`select_track`/`add_track`/`remove_track`/`switch_radio`/`set_permissions`/`reset_invite`/`kick`/`transfer_host`/`dissolve`/`reaction`）
- `GET  {BASE_PATH}/api/proxy/{stream|cover|lyrics}?room=...&track=...&member=...&gen=...&exp=...&sig=...` — 游客单曲临时签名代理

---

## 本地开发与单元测试

```bash
go test -v -race ./...
```
