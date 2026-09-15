package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `waitx — 等到条件成立（until …; do sleep; done 的现代、可观测替代）

阻塞直到给定目标满足就绪条件（文件出现、TCP 可连、HTTP 探活）。
等到条件成立；默认不修改系统状态（只读探测：stat / TCP connect / HTTP GET）。
kind 是目标类型名词，不是子命令。

用法：
  waitx [选项] <kind> <target>

  kind 为 file / tcp / http（大小写不敏感）。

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
  #   {"tool":"waitx","version":"0.1.0","command":"waitx","ok":true,...}

退出码：
  0 成功（条件已满足）
  1 --once 且本次探测不满足
  2 用法错误（未知 flag、缺 kind/target、非法 kind、选项组合非法等）
  3 输入无效（duration / URL / host:port / 状态码列表无法解析）
  5 --once 且 file --contains 权限不足
  124 等待超过 --timeout

`
