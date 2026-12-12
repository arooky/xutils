# waitx · 等待文件就绪

假设上游任务完成后会生成 `ready.txt`。先在演示目录建一个同名文件，验证就绪分支。

```sh
waitx --once file ready.txt
```

只检查一次。文件已经存在时显示 `ready`，立即成功。

## 给等待设置期限

```sh
waitx --timeout 2s file ready.txt
```

如果文件还没出现，最多等待两秒。超过期限返回 124。

## 使用提示

存在不代表写完。由生产方在完成写入后单独创建就绪标记，可以避免过早读取。

[完整参数、结果与退出码](../../tools/waitx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
