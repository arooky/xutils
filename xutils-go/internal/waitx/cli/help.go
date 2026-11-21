package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `waitx — 等到条件成立（until …; do sleep; done 的现代、可观测替代）

阻塞直到给定目标满足就绪条件（文件出现、TCP 可连、HTTP 探活、进程退出、Unix 流套接字可连、按进程名等到存在、UDP 收到应答）。
探测本身只读（stat / TCP connect / HTTP GET 或 HEAD / 进程存在性查询 / AF_UNIX connect / 进程名快照 / 一次空 UDP 数据报）；可选在就绪后执行 -- 后面的命令。
--invert 等到条件为否（文件不存在或为空、TCP/Unix 连不上、HTTP 非期望状态、进程存在、该名进程都不在、UDP 无应答）。
kind 是目标类型名词，不是子命令。外部命令必须放在 -- 之后。

用法：
  waitx [选项] <kind> <target>
  waitx [选项] udp <host> <port>
  waitx [选项] <kind> <target> -- 命令 [命令参数...]

  kind 为 file / tcp / http / pid / unix / name / udp（大小写不敏感）。
  缺 -- 时只等待、不执行命令（与 v0.1 一致）。
  缺 --invert 时 file/tcp/http 探测规则与 v0.3 一致。
  pid 缺省等到该 PID 不存在；--invert 等到进程存在。
  name 缺省等到至少有一个匹配进程；--invert 等到该名都不在。
  udp 发一次空 UDP 数据报并等到应答；超时 / ICMP 拒绝均不满足（不得把超时当成功）。
  udp 目标为 host:port 或 host port；本版不加 --ipv4/--ipv6，使用 DualStack。
  http 缺省 GET；--method GET|HEAD、--header Name:Value 与 --user name:password 仅用于 http。
  --user 发出 Authorization: Basic；JSON / 人类轨 / -v 不打印明文密码。
  unix 等到 AF_UNIX 流套接字可 connect；Windows 不支持 AF_UNIX 时退出码 3。

`

const helpExamples = `示例：
  # 一次检查：当前目录已存在
  waitx --once file .
  #   file  .  ready  <elapsed>                                    退出码 0

  # 等待文件出现（默认超时 30s；文件已存在则立即返回）
  waitx --timeout 30s file ./ready.txt
  #   已存在 → ready 一行，退出码 0；一直不出现 → 退出码 124

  # 一次检查关闭端口（通常未监听）
  waitx --once tcp 127.0.0.1:1
  #   waitx: tcp 127.0.0.1:1 not ready (...)                       退出码 1

  # JSON 机器轨
  waitx --json --once file .
  #   {"tool":"waitx","version":"0.9.2","command":"waitx","ok":true,...}

  # 就绪后执行命令
  waitx --once file . -- hostname
  #   stdout 为 hostname 输出（无 ready 行）；退出码 0

  # --invert：文件不存在则成功
  waitx --invert --once file ./gone.txt
  #   file  ./gone.txt  ready  <elapsed>                           退出码 0

  # --invert：当前目录已存在则为否
  waitx --invert --once file .
  #   waitx: file . not ready (exists)                             退出码 1

  # 一次检查：不存在的 PID（--once 立即成功，不会挂死）
  waitx --once pid 999999
  #   pid  999999  ready  <elapsed>                                退出码 0

  # 一次检查：HTTP HEAD（关闭端口，通常未监听）
  waitx --once --method HEAD http http://127.0.0.1:1/
  #   waitx: http http://127.0.0.1:1/ not ready (...)              退出码 1

  # 一次检查：自定义请求头（关闭端口，通常未监听）
  waitx --once --header X-Waitx:1 http http://127.0.0.1:1/
  #   waitx: http http://127.0.0.1:1/ not ready (...)              退出码 1

  # 一次检查：不存在的 Unix 套接字路径（--once 立即结束）
  waitx --once unix ./no-such-waitx.sock
  #   支持 AF_UNIX → not ready，退出码 1；不支持 → 退出码 3

  # 一次检查：不存在的进程名（--once 立即结束，不会挂死）
  waitx --once name no-such-waitx-proc-xyz
  #   waitx: name no-such-waitx-proc-xyz not ready (not found)      退出码 1

  # --invert：该名进程都不在则成功
  waitx --invert --once name no-such-waitx-proc-xyz
  #   name  no-such-waitx-proc-xyz  ready  <elapsed>               退出码 0

  # 一次检查关闭 UDP 端口（host:port；无应答或 ICMP 拒绝，不得把超时当成功）
  waitx --once --timeout 2s udp 127.0.0.1:1
  #   waitx: udp 127.0.0.1:1 not ready (...)                       退出码 1

  # 一次检查关闭 UDP 端口（host port 分开写）
  waitx --once --timeout 2s udp 127.0.0.1 1
  #   waitx: udp 127.0.0.1:1 not ready (...)                       退出码 1

  # --invert：UDP 无应答则成功
  waitx --invert --once --timeout 2s udp 127.0.0.1:1
  #   udp  127.0.0.1:1  ready  <elapsed>                           退出码 0

  # 一次检查：HTTP Basic（关闭端口，通常未监听；Authorization 由 httptest 覆盖）
  waitx --once --user waitx:secret http http://127.0.0.1:1/
  #   waitx: http http://127.0.0.1:1/ not ready (...)              退出码 1

`

const helpExitCodes = `退出码：
  0 成功（条件已满足或 --invert 下条件为否，且无 -- 或命令退出 0）
  1 --once 且本次探测不满足（含 --invert 时条件仍为是；自身 pid / 不存在进程名 / 关闭 UDP --once 走本码，不是 124）
  2 用法错误（未知 flag、缺 kind/target、有 -- 但缺命令、未知 --method、--user 用于非 http、选项组合非法等）
  3 输入无效（duration / URL / host:port / udp host port / 状态码列表 / pid / --header / --user 缺冒号或空用户 / unix 空路径 / name 空进程名；Windows 不支持 AF_UNIX）
  5 --once 且 file --contains 权限不足，或 name 进程表无法枚举（invert 不把权限失败当成消失）
  124 等待超过 --timeout
  126 探测成功后命令找到但无法启动
  127 探测成功后命令未找到
  130 等待阶段 Ctrl+C / SIGINT（包括 --invert，不执行后续命令）
  143 等待阶段 SIGTERM（仅 Unix，不执行后续命令）
  透传 探测成功后命令的非 0 退出码

`
