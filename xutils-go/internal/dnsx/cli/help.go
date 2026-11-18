package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `dnsx — 一次 DNS 解析解释器

对用户明确指定的主机名做 DNS 解析（默认 A 与 AAAA，并报告耗时）。
--type 可改为 MX / TXT / NS / CNAME / PTR / SOA。缺省走系统解析器；--server 对该服务器查询（默认端口 53）。
--compare-system 须同时给 --server，比较两侧所求类型的 RDATA 集合。
--cname 缺省关：A/AAAA 且 --server 时列出 Answer 中的 CNAME 链。
--repeat <n> 缺省不加：连续查 n 次（n≥2）并比较各次 RDATA 是否一致。
--ttl 缺省不加：--server 通道把每条所求类型 RR 的 TTL 秒写入输出；无 --server 则用法错误。
位置参数恰好为 - 时，从 stdin 逐行读取显式名字并查询。默认串行；--jobs <n> 最多 n 个名字同时查询，输出仍按输入顺序。
不是 dig/nslookup 全家桶；立刻查询并给出退出码。

用法：
  dnsx [选项] <name>
  dnsx [选项] -

`

const helpExamples = `示例：
  # 默认解析 localhost（A 和/或 AAAA）
  dnsx localhost
  #   A: / AAAA: 分组地址，末行 elapsed: <ms>                    退出码 0

  # JSON 机器轨
  dnsx --json localhost
  #   {"tool":"dnsx","version":"0.11.1","command":"dnsx","ok":true,...}

  # 仅查询 A
  dnsx --type A localhost
  #   仅 A 分组（本机 localhost 有 A 时）                          退出码 0

  # NXDOMAIN（RFC 2606 .invalid；测试用注入锁死，不访问系统解析器）
  dnsx no-such-host.invalid
  #   退出码 4

  # 仅查询 MX（测试用注入或 127.0.0.1 桩锁死）
  dnsx --type MX localhost
  #   有记录时退出码 0

  # 指定服务器（默认端口 53）
  dnsx --server 127.0.0.1 localhost
  #   对该服务器:53 查询；测试用自建桩，不把公网当门禁

  # 非法 --server
  dnsx --server "bad server" localhost
  #   退出码 3

  # 比较系统解析器与指定服务器
  dnsx --server 127.0.0.1 --compare-system localhost
  #   必须同时有 --server；测试用注入+自建桩，不把公网当门禁

  # 无 --server 却比较
  dnsx --compare-system localhost
  #   退出码 2

  # 展示 CNAME 链（缺省关）
  dnsx --server 127.0.0.1 --cname localhost
  #   A/AAAA 查询列出 Answer 中的链；测试用自建桩，不把公网当门禁

  # 仅查询 CNAME（不跟到 A；测试用注入或桩锁死）
  dnsx --type CNAME localhost
  #   有记录时退出码 0

  # 连续查询并比较 RDATA（缺省不加）
  dnsx --server 127.0.0.1 --repeat 2 localhost
  #   连续查 2 次；测试用自建桩，不把公网当门禁

  # 非法 --repeat
  dnsx --repeat 1 localhost
  #   退出码 3

  # 记录 RR 的 TTL 秒（缺省不加）
  dnsx --server 127.0.0.1 --ttl localhost
  #   对该服务器:53 查询并给出 TTL 秒；测试用自建桩，不把公网当门禁

  # 无 --server 却要 TTL
  dnsx --ttl localhost
  #   退出码 2

  # 反向解析 PTR（IP 字面量写成 arpa 再查；测试用桩锁死）
  dnsx --type PTR 127.0.0.1
  #   桩上有记录时退出码 0

  # 查询 SOA 权威记录（测试用桩锁死）
  dnsx --type SOA localhost
  #   桩上有记录时退出码 0

  # 从 stdin 逐行批量查询（唯一位置参数 -）
  dnsx --type A -
  #   每行一个名字，串行查询；测试注入锁死，不把公网当门禁

  # 批量与 --repeat 互斥
  dnsx --repeat 2 -
  #   与显式 --repeat 或 --compare-system 互斥，退出码 2；不读 stdin

  # stdin 批量有界并发（缺省 1，即串行；输出仍按输入顺序）
  dnsx --jobs 4 --type A -
  #   最多 4 个名字同时查询；不传 --jobs 或 --jobs 1 时与串行字节相同

退出码：
  0 至少一条所求类型记录；比较 / --repeat 时集合相同；批量时每个名字都成功
  1 无记录或查找失败；比较 / --repeat 时集合不同；批量聚合时 1 盖过 4；stdin/stdout I/O 错误（io_error）
  2 用法错误（未知 flag、缺参数、--timeout ≤ 0、无 --server 却 --compare-system、无 --server 却 --ttl、--repeat 与 --compare-system 同用、批量与显式 --repeat 或 --compare-system 同用、单名字查询却显式 --jobs）
  3 输入无效（duration / --type / 主机名 / --server / --repeat / --jobs 无法解析或 --jobs 不在 1–64；主机名含 Unicode 空白；stdin 全空或坏行）
  4 NXDOMAIN（名字不存在；比较 / --repeat 不因 NXDOMAIN 返回 4；批量时没有 1 或 124 才取 4）
  124 查找撞上 --timeout 墙钟（批量任一名字超时则总退出码 124；每个名字从自己开始查询时计时）。取消进行中的查询不改记为 124
  130 收到 SIGINT，停止查找（批量停止派发，取消在途查询，只保留已写出的连续前缀）
  143 收到 SIGTERM，停止查找（批量停止派发，取消在途查询，只保留已写出的连续前缀）
  stdout 断管走写失败（退出码 1，stderr 说明 io_error），不用信号 141 结束；已开始的批量取消剩余查询
  批量读取或预校验失败后的错误写出同样如此，返回前恢复默认处置；此时不发 DNS。stdout 正常时全空或坏行仍是 3，读取失败仍是 1

`
