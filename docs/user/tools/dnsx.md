# dnsx · 核对域名解析结果

如果应用连接到了意外的地址，先查看当前系统给出的解析结果。用 `localhost` 试一下，也可以替换为自己的域名。

```sh
dnsx localhost
```

系统可能读取本机配置、缓存或查询 DNS。需要确认某台 DNS 服务器实际返回什么时，指定服务器和记录类型。

## 核对指定服务器的记录

假设本机测试服务器监听 5353 端口，配置了 `demo.test` 的 A 记录。请把服务器地址、端口和域名换成你自己的测试配置。

```sh
dnsx --server 127.0.0.1:5353 --type A demo.test
```

若配置的地址是 `192.0.2.1`，应在 `A` 下看到这个值。地址正确但服务仍无法访问时，可用 [portcheck](portcheck.md) 检查目标端口。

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
