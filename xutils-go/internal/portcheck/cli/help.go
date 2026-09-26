package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `portcheck — 一次性 TCP/UDP 可连接性检查

对用户明确指定的主机与端口做一次探测：缺省 TCP（三次握手成功即关闭）；
加 --udp 则发一次空 UDP 数据报。不是端口扫描器；立刻探一次并给出退出码。
等到端口可连请用 waitx tcp。

用法：
  portcheck [选项] <host:port>
  portcheck [选项] <host> <port>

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
  #   {"tool":"portcheck","version":"0.3.1","command":"portcheck","ok":false,...}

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

退出码：
  0 TCP 可连接，或 UDP 收到应答
  1 本次探测不通（拒绝、超时、DNS 失败等；UDP 超时亦为 1）
  2 用法错误（未知 flag、缺参数、--timeout ≤ 0、--ipv4 与 --ipv6 同现）
  3 输入无效（duration / host:port / 端口无法解析）

`
