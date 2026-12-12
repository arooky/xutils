# retryx · 为偶发失败限定重试次数

确认 hostname 可用后查看主机名。失败会重新执行命令，只重试能安全重复的操作。

```sh
retryx -- hostname
```

## 限制尝试次数

先用本机 Git 验证成功即停的行为。只对可以安全重复执行的命令使用重试。

```sh
retryx --max-attempts 3 -- git --version
```

第一次成功就结束，最多尝试三次。

## 观察连续失败

```sh
retryx --max-attempts 2 --delay 100ms -- git --xutils-invalid-option
```

这里故意给 Git 一个不存在的选项。应看到失败，最多尝试两次，间隔 100 毫秒。

## 使用提示

参数拼错时增加重试次数没有帮助。先单独执行分隔符后面的命令，确认失败是否可能自行恢复。

[完整参数、结果与退出码](../../tools/retryx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
