package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `portcheck — 一次性 TCP/UDP 可连接性检查

对用户明确指定的主机与端口做一次探测：缺省 TCP（三次握手成功即关闭）；
加 --udp 则发一次空 UDP 数据报。不是端口扫描器；立刻探一次并给出退出码。
等到端口可连请用 waitx tcp。

位置参数恰好为 - 时，从 stdin 逐行读取目标（每行一个 host:port 或 [ipv6]:port），
先校验全部行再逐个串行探测；全部通为 0，任一不通为 1。不做范围、网段或通配。

用法：
  portcheck [选项] <host:port>
  portcheck [选项] <host> <port>
  portcheck [选项] -

`

const helpExamples = `示例：
  # 一次检查关闭端口（端口 1 通常未监听）
  portcheck 127.0.0.1:1
  #   127.0.0.1:1  closed  <elapsed>  <reason>                    退出码 1

  # 主机与端口分开写
  portcheck 127.0.0.1 1
  #   127.0.0.1:1  closed  <elapsed>  <reason>                    退出码 1

  # JSON 机器轨
  portcheck --json 127.0.0.1:1
  #   {"tool":"portcheck","version":"0.4.0","command":"portcheck","ok":false,...}

  # 缩短拨号超时
  portcheck --timeout 500ms 127.0.0.1:1
  #   退出码 1（不通；超时预算只约束探测）

  # 强制 IPv4
  portcheck --ipv4 127.0.0.1:1
  #   127.0.0.1:1  closed  <elapsed>  <reason>                    退出码 1

  # 强制 IPv6
  portcheck --ipv6 [::1]:1
  #   [::1]:1  closed  <elapsed>  <reason>                        退出码 1

  # 一次性 UDP 探测（关闭/无应答端口）
  portcheck --udp 127.0.0.1:1
  #   127.0.0.1:1  closed  <elapsed>  <reason>                    退出码 1

  # 从 stdin 批量检查（每行一个目标；-q 每个目标一行；--json 为 JSONL）
  printf '127.0.0.1:1\n[::1]:1\n' | portcheck -q -
  #   closed
  #   closed                                                      退出码 1

退出码：
  0 TCP 可连接，或 UDP 收到应答；批量时全部目标都通
  1 本次探测不通（拒绝、超时、DNS 失败等；UDP 超时亦为 1）；批量时任一不通；
    批量读 stdin 或写 stdout 失败（io_error）
  2 用法错误（未知 flag、缺参数、--timeout ≤ 0、--ipv4 与 --ipv6 同现、- 与其它位置参数同用）
  3 输入无效（duration / host:port / 端口无法解析；批量 stdin 全空或含坏行，零探测）
  130 / 143 收到 SIGINT / SIGTERM（批量时不再探测后面的目标）

`
