# Aurora Music 0.4.29 发布说明

## 本版重点：WorkingSet / 句柄长跑趋势

高级诊断运行资源新增：

- WorkingSet 当前值与本次诊断峰值；
- 进程句柄当前值与本次诊断峰值；
- JVM 堆、线程、运行时长继续保留；
- 每 2 秒刷新；
- 不打开音频设备。

Windows 实测采样：

```text
RESOURCE: working=100MiB handles=500 heap=13MiB threads=5
```

这是轻量实时趋势，不是 8 小时长跑结论。

## 测试

- 全量：**205 通过 / 0 失败 / 35 跳过**
- Windows 进程指标测试通过
- 所有自动化测试无声运行

## 产物

- 安装包：213,682,375 字节
  - SHA-256 `708c96493ca20bd43ebd2961914600a73aa962eebe6a045b35e397d98ed3daa8`
- 便携版：218,810,281 字节
  - SHA-256 `56306375e36d69d25b04c8fa0742247407dca17c3c9b3faf4d1b685a78a27371`
