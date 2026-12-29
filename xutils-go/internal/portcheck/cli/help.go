package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `portcheck — 检查一次 TCP 或 UDP 端口是否可达

示例：连接本机服务
  # 先确认自己的 TCP 服务正在监听，把 8080 换成实际端口。
  portcheck 127.0.0.1:8080
  open 表示 TCP 连接成功，refused 表示收到拒绝。
  端口可达不能证明业务请求成功。

默认建立一次 TCP 连接后立即关闭。加 --udp 会发出一个空数据报。
UDP 收到应答为 reply，已发送但等到超时为 no_reply，无法据此断定端口关闭。
resolve_failed 表示解析失败，timeout 表示连接或发送超时，其余失败为 unreachable。
单目标和清单的状态词一致。脚本用 --json 读 result.status 和 result.reachable。
等到端口可连请用 waitx tcp。
IPv6 与端口合写时要加方括号，分开写时用裸地址。端口只接受 1 到 65535 的十进制数字。

位置参数恰好为 - 时，从 stdin 逐行读取目标（每行一个 host:port 或 [ipv6]:port），
先校验全部行再逐个串行探测；全部通为 0，任一不通为 1。不做范围、网段或通配。
单行最多 1 MiB，原始输入最多 16 MiB、65536 个非空行。超限返回 1，不发起探测。

用法：
  portcheck [选项] <host:port>
  portcheck [选项] <host> <port>
  portcheck [选项] -

`

const helpExamples = `示例：
  # 以下负例假定本机端口 1 拒绝 TCP 连接，请先核实端口状态
  portcheck 127.0.0.1:1
  #   127.0.0.1:1  refused  <elapsed>  <reason>                    退出码 1

  # 主机与端口分开写
  portcheck 127.0.0.1 1
  #   127.0.0.1:1  refused  <elapsed>  <reason>                    退出码 1

  # JSON 机器轨
  portcheck --json 127.0.0.1:1
  #   {"tool":"portcheck","version":"0.5.0","command":"portcheck","ok":false,...}

  # 缩短拨号超时
  portcheck --timeout 500ms 127.0.0.1:1
  #   退出码 1（不通；超时预算只约束探测）

  # 强制 IPv4
  portcheck --ipv4 127.0.0.1:1
  #   127.0.0.1:1  refused  <elapsed>  <reason>                    退出码 1

  # 强制 IPv6
  portcheck --ipv6 [::1]:1
  #   [::1]:1  refused  <elapsed>  <reason>                        退出码 1

  # 一次性 UDP 探测，以下假定对方没有回复
  portcheck --udp 127.0.0.1:1
  #   127.0.0.1:1  no_reply  <elapsed>  timeout                    退出码 1

  # 从 stdin 批量检查（每行一个目标；-q 每个目标一行；--json 为 JSONL）
  printf '127.0.0.1:1\n[::1]:1\n' | portcheck -q -
  #   refused
  #   refused                                                      退出码 1

  # 混合批量（8080 在监听、1 未监听；两行都写出）
  printf '127.0.0.1:8080\n127.0.0.1:1\n' | portcheck -
  #   127.0.0.1:8080  open            <elapsed>
  #   127.0.0.1:1     refused         <elapsed>  <reason>                  退出码 1

退出码：
  0 TCP 可连接，或 UDP 收到应答；批量时全部目标都通；输出必须成功写出
  1 本次探测不通（拒绝、超时、DNS 失败等；UDP 超时亦为 1）；批量时任一不通；
    批量读 stdin 或写 stdout 失败（io_error）；原成功遇到输出失败（含短写）
    单目标用法/输入错误仍保留 2/3；批量 JSON 预检写失败为 1
    Unix 单目标断管沿用 SIGPIPE；批量断管为 1；stderr 失败不重试
  2 用法错误（未知 flag、缺参数、--timeout ≤ 0、--ipv4 与 --ipv6 同现、- 与其它位置参数同用）
  3 输入无效（duration / host:port / 端口无法解析；批量 stdin 全空或含坏行，零探测）
  130 / 143 收到 SIGINT / SIGTERM（Windows 仅 Ctrl+C，读取清单时也可中断）

`
