# timex · 量一次命令要跑多久

先用一条没有写入副作用的命令测速。示例要求已安装 Git。

```sh
timex -- git --version
```

先看到 Git 自己的输出，再看 `Duration` 和 `Exit code`。短命令的耗时也包括进程启动开销。

## 先预热再比较多轮结果

```sh
timex --runs 3 --warmup 1 -- git --version
```

程序实际执行四次。第一轮预热，只有后三轮进入统计。

## 使用提示

重复执行可能改变缓存或文件。比较两次结果时保持工作目录、输入和预热设置一致。

[完整参数、结果与退出码](../../tools/timex.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
