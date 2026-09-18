package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `dnsx — 一次系统 DNS 解析解释器

对用户明确指定的主机名做一次系统 DNS 解析（默认 A 与 AAAA，并报告耗时）。
--type 可改为 MX / TXT / NS。不是 dig/nslookup 全家桶；立刻查一次并给出退出码。

用法：
  dnsx [选项] <name>

`

const helpExamples = `示例：
  # 默认解析 localhost（A 和/或 AAAA）
  dnsx localhost
  #   A: / AAAA: 分组地址，末行 elapsed: <ms>                    退出码 0

  # JSON 机器轨
  dnsx --json localhost
  #   {"tool":"dnsx","version":"0.2.0","command":"dnsx","ok":true,...}

  # 仅查询 A
  dnsx --type A localhost
  #   仅 A 分组（本机 localhost 有 A 时）                          退出码 0

  # NXDOMAIN（RFC 2606 .invalid）
  dnsx no-such-host.invalid
  #   退出码 4

  # 仅查询 MX（本机 localhost 通常无 MX）
  dnsx --type MX localhost
  #   有记录 0 / 无记录 1 / NXDOMAIN 4（不把公网当门禁）

退出码：
  0 至少一条所求类型记录
  1 无记录或查找失败（SERVFAIL 等）
  2 用法错误（未知 flag、缺参数、--timeout ≤ 0）
  3 输入无效（duration / --type / 主机名无法解析）
  4 NXDOMAIN（名字不存在）
  124 查找撞上 --timeout 墙钟

`
