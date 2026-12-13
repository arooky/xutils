这是 xutils 的首个公开版本，包含 30 个独立命令。可以整套安装，也可以只安装需要的工具。

### 本版功能

- **文件检查**　用 `headx` 从文件头识别类型，`encx` 查看文本编码和换行，`hashx` 校验文件或目录。
- **进程排查**　用 `ownx` 找到端口对应的进程，再用 `proctree` 追溯启动它的父进程。
- **环境对比**　用 `driftx` 查出 PATH 相比上次快照有哪些变化，用 `runx` 记录命令输出和退出状态。

[全部命令](@REPO@/tree/xutils-v@VERSION@#命令一览) · [通过 Scoop 或 APT 安装](@REPO@/blob/xutils-v@VERSION@/INSTALL.md)

### 下载

| 平台 | 便携包 |
| --- | --- |
| Windows 11 x64 | [xutils-@VERSION@-windows-x64.zip](@DOWNLOAD@/xutils-@VERSION@-windows-x64.zip) |
| Ubuntu 24.04、26.04 x64 | [xutils-@VERSION@-linux-x64.tar.gz](@DOWNLOAD@/xutils-@VERSION@-linux-x64.tar.gz) |

使用 [SHA256SUMS](@DOWNLOAD@/SHA256SUMS) 核对文件，完整解压后从 `bin` 运行。
