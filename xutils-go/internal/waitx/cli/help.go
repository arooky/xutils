package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `waitx — 等到条件成立（until …; do sleep; done 的现代、可观测替代）

阻塞直到给定目标满足就绪条件（文件出现、TCP 可连、HTTP 探活）。
探测本身只读（stat / TCP connect / HTTP GET）；可选在就绪后执行 -- 后面的命令。
kind 是目标类型名词，不是子命令。外部命令必须放在 -- 之后。

用法：
  waitx [选项] <kind> <target>
  waitx [选项] <kind> <target> -- 命令 [命令参数...]

  kind 为 file / tcp / http（大小写不敏感）。
  缺 -- 时只等待、不执行命令（与 v0.1 一致）。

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
  #   {"tool":"waitx","version":"0.2.0","command":"waitx","ok":true,...}

  # 就绪后执行命令
  waitx --once file . -- hostname
  #   stdout 为 hostname 输出（无 ready 行）；退出码 0

退出码：
  0 成功（条件已满足，且无 -- 或命令退出 0）
  1 --once 且本次探测不满足
  2 用法错误（未知 flag、缺 kind/target、有 -- 但缺命令、选项组合非法等）
  3 输入无效（duration / URL / host:port / 状态码列表无法解析）
  5 --once 且 file --contains 权限不足
  124 等待超过 --timeout
  126 探测成功后命令找到但无法启动
  127 探测成功后命令未找到
  透传 探测成功后命令的非 0 退出码

`
