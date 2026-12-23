# dnsx · 通过指定解析器核对地址

通过系统解析器查询本机地址。系统可能访问 DNS，解析结果取决于本机配置。

```sh
dnsx localhost
```

## 核对指定服务器的记录

示例假定你在本机 5353 端口运行了测试 DNS 服务，给 `demo.test` 配置了 A 记录。使用自己的解析器时请同时替换地址和域名。

```sh
dnsx --server 127.0.0.1:5353 --type A demo.test
```

假如测试服务配置的是 `192.0.2.1`，就应在 A 记录下看到这个地址。

## 查看记录的缓存时间

```sh
dnsx --server 127.0.0.1:5353 --type A --ttl demo.test
```

一起查看 TTL。重复查询时注意缓存时间，避免把缓存中的旧值误认为刚发布的值。

## 重复查询超时后怎么看结果

```sh
dnsx --server 127.0.0.1:5353 --type A --repeat 3 --timeout 1s --json demo.test
```

三次查询共用一秒。假如第一次得到地址，第二次耗尽剩余时间，第三次就不会开始。退出码为 124，`result.match` 为 false。`result.records` 仍是第一次的地址，`result.requested` 为 3，`result.completed` 为 1。

| 轮次 | `result.attempts[].status` | `records` |
|---|---|---|
| 第一次 | `completed` | 第一次得到的地址 |
| 第二次 | `timeout` | `[]` |
| 第三次 | `not_started` | `[]` |

空应答也算 `completed`，解析出错则记为 `failed`。从 0.13.0 起，脚本请按 `status` 判断每轮的情况。不要用空数组推测执行状态。若总时间在两轮之间用完，后续各轮会直接标为 `not_started`。判断整条命令超时请用退出码 124 或 `error.code == "timeout"`。

不用 `--json` 时，各轮标题直接显示状态，`completed: 1/3` 表示三次中完成了一次。`-q` 仍只显示比较结果。这里统计的是解析轮次，无法据此推算 DNS 报文数。

## 使用提示

指定服务器的 UDP 应答被截断时，dnsx 会在剩余时间内改用 TCP 查询一次。TCP 应答仍被截断时，dnsx 会丢弃不完整的记录并退出 1。请检查服务器能否通过 TCP 返回完整应答。

单次查询收到完整应答但没有所选类型的记录时，退出 1。加上 `--json`，可以看到 `error.code` 为 `no_records`，`result.records` 为 `[]`。批量查询中对应的行也返回空数组。查询失败（`lookup_failed`）同样退出 1，请按错误码区分原因。查询超时（`timeout`）退出 124。

`--repeat 2` 比较两次查询的记录集合。没有所选类型的记录（NODATA）和域名不存在（NXDOMAIN）都按空集合比较。两次都为空时，`result.match` 为 true，退出 0。此时 `result.records` 和每次尝试的 `records` 都是 `[]`。脚本请检查退出码和 `result.match`，不要用 `null` 判断是否匹配。

[完整参数、结果与退出码](../../tools/dnsx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
