# logx · 从日志中找出失败请求

通过管道筛选含 refused 的消息。缺少时间或级别时相应列显示 -，没有命中也成功。

```sh
echo "connection refused" | logx --contains refused -
```

## 筛选日志文件

在 `app.log` 放两行文本，一行含 ready，另一行含 connection refused。

```sh
logx --contains 'connection refused' app.log
```

只看包含完整短语的事件。示例没有时间和级别，输出中这两列以 `-` 占位。

## 保留结构化结果

```sh
logx --json --contains ready app.log
```

查看匹配事件的机器输出。传给后续程序时保持标准错误单独输出。

## 使用提示

没有匹配时先检查原文和大小写。输入是结构化日志时，先确认每行是不是一个完整 JSON 对象。

[完整参数、结果与退出码](../../tools/logx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
