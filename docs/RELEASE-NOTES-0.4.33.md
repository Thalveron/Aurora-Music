# Aurora Music 0.4.33 发布说明

## 本版重点：便携 ZIP 可复现（P-09）

- 便携 ZIP 使用固定 `SOURCE_DATE_EPOCH` 时间戳；
- 文件按路径排序；
- 固定 ZIP 条目属性和压缩参数；
- 同一 payload 连续两次构建 SHA-256 完全一致；
- 默认时间戳：`2026-11-29T00:00:00Z`；
- 可用 `SOURCE_DATE_EPOCH` 覆盖。

实测：

```text
0c34827f41708dfb92fa1466a47b2ca645bbafa4221dcf0d86e64a8343971cc1
0c34827f41708dfb92fa1466a47b2ca645bbafa4221dcf0d86e64a8343971cc1
```

这是**便携 ZIP 的 bit-for-bit 可复现**，不是安装包或整条工具链的可复现。

## 边界

- 安装包仍含 NSIS/PE 时间戳，不可 bit-for-bit；
- Kotlin/FFmpeg/GCC 构建产物仍可能受路径/时间影响；
- 完整链 bit-for-bit 可复现仍需固定 PE 时间戳和工具链。

## 测试

- 应用测试沿用 0.4.32：**207 通过 / 0 失败 / 35 跳过**
- 打包/哈希校验通过
- 所有自动化测试无声运行

## 产物

- 安装包：213,724,791 字节
  - SHA-256 `0ece286a84e2b6552b37273fa29391469cfcbfb162771d1e415509c608328325`
- 便携版：218,816,946 字节
  - SHA-256 `80b82e47374ade01e8972f3bda9f1ee7acf2b97d3ac044d3e73fb1634afab578`
