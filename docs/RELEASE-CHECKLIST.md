# 发布前检查清单

版本：0.4.20  
永久规范：[DEVELOPMENT-POLICY.md](DEVELOPMENT-POLICY.md)

## 软件功能

- [x] libmpv 默认正式引擎
- [x] Aurora Native 实验性引擎，默认关闭
- [x] 单一活动引擎、独立配置、切换恢复
- [x] 本地 WAV/FLAC/MP3/Ogg Opus/ALAC/AAC/DSF/DFF
- [x] 设备选择、seek、暂停/恢复、端点音量
- [x] 逐曲采样率切换、同格式 gapless
- [x] Subsonic FLAC/MP3/WAV 真流式
- [x] 服务器 faststart ALAC/AAC、Ogg Opus、DSF/DFF→DoP
- [x] 有界缓冲、背压、Range 续传、HTTP watchdog
- [x] 设备掉线注入回退
- [x] IMMNotificationClient 设备刷新
- [x] 位完美软件验证：PCM/声道/音量/DSP/重采样
- [x] DSD/DoP 软件验证：DSF/DFF、marker、payload
- [x] 无声测试 sink
- [x] 高级诊断页面；主设置不展示硬件验证状态
- [x] FFmpeg 共享 DLL、版本/哈希锁定、许可证
- [x] 安装包/便携版/哈希/许可证校验

## 永久范围外（不作为发布门槛）

- [ ] 真实 DAC 位完美/ADC 回采
- [ ] 专业 ASIO 硬件矩阵
- [ ] 真实 DSD DAC/Native DSD-DoP
- [ ] 真实 USB DAC 热插拔/热稳定

这些项目已由 [DEVELOPMENT-POLICY.md](DEVELOPMENT-POLICY.md) 永久移出强制验收范围，不是未完成任务。

## 软件可选改进（不阻塞发布）

- [ ] 服务器流式解码/动态缓冲进一步优化
- [ ] 本地大文件流式解码
- [ ] 网络错误 UI/重试策略
- [ ] 8 小时软件 soak（稳定性参考，不是硬件门槛）
- [ ] 构建 bit-for-bit 可复现
- [ ] 最终法务/许可证审计、代码签名

## 发布命令

```powershell
python desktop/packaging/package.py
python .devtools/make_payload.py
python .devtools/portable.py
python desktop/packaging/verify_release.py
```

## 测试命令

```powershell
# 默认无声（aurora.audio.silent=1）
gradle -p desktop test

# 需要真实设备时必须显式关闭 silent
gradle -p desktop test -Paurora.audio.silent=0
```

## 诚实声明

- 位完美软件验证不等于 DAC 端位完美；主设置不展示硬件验证状态。
- libmpv DFF/DoP 不支持，只能显式路由 native。
- DSD 只验证到提交层/软件层，不宣称真实 DSD DAC。
- 硬件验证已移出强制范围，不再反复汇报。
