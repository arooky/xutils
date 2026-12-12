# hashx · 确认文件内容是否一致

在临时目录准备 `before.txt`，把它原样复制为 `copy.txt`。

```sh
hashx before.txt
```

查看文件摘要。远程下载时还需要从可信渠道得到预期摘要。

## 直接比较两个文件

```sh
hashx compare before.txt copy.txt
```

原样复制时输出 `equal`。修改副本的一行后再比较即可看到差异。

## 使用提示

内容相同无法证明来源相同，换行或字节顺序标记改变也会影响摘要。

[完整参数、结果与退出码](../../tools/hashx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
