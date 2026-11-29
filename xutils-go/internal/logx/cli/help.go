package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.5、§3）。

const helpHeader = `logx — 文本与 JSONL 日志抽事件与时间线

读一份或多份文本日志（普通文件或目录），抽出带时间戳与级别的事件，可按最低级别、时间窗（绝对时刻或相对现在的 duration）、已提取 message 的字面量子串或 Go 正则过滤并打一条时间线。
可用 -A/-B/-C 在直接命中前后按事件（不是物理行）补上下文；静态扫描与 -f 跟随都可用，跟随时每个文件各自维护窗口。目录递归普通文件，不跟随目录链接。多文件按时间戳合并。可选 -f/--follow 先输出当前已匹配事件再跟随增长（目录只跟随本次扫描到的文件）。--json 与 -f 同用时每条新输出事件一行完整 envelope（JSONL）。不是 ELK；不做 Event Log ingest、SQL/Nginx 专用解析或 AI explain。与 linex 分界：linex 数行，logx 抽事件。

用法：
  logx [选项] <file>...

`

const helpExamples = `示例：
  # 人类轨时间线
  logx samples/fixtures/logx/app.log
  #   每行 timestamp<TAB>level<TAB>message                               退出码 0

  # 按最低级别过滤并输出 JSON
  logx --level error --json samples/fixtures/logx/app.log
  #   {"tool":"logx","version":"0.11.2","command":"logx","ok":true,...}

  # 多文件按时间戳合并
  logx --json samples/fixtures/logx/app.log samples/fixtures/logx/worker.log
  #   events 按时间戳交错，每条 events[].path 标明来源                    退出码 0

  # 相对时间窗（最近 10 分钟）
  logx --since 10m --json samples/fixtures/logx/recent.log
  #   只保留冻结 now 往回 10 分钟内的事件                               退出码 0

  # 跟随文件，EOF 后空闲结束（禁止无限 follow）
  logx -f --idle-timeout 500ms samples/fixtures/logx/app.log
  #   先打出当前已匹配事件，空闲 500ms 后结束                             退出码 0

  # --json -f：JSONL，每条匹配事件一行完整 envelope（禁止无限 follow）
  logx --json -f --idle-timeout 500ms samples/fixtures/logx/app.log
  #   每条新匹配事件一行 envelope；空闲结束不另写汇总                     退出码 0

  # 目录递归普通文件
  logx --json samples/fixtures/logx
  #   递归目录下普通文件；events[].path 为实际文件；paths 仍是目录        退出码 0

  # 目录递归并排除
  logx --exclude worker.log --json samples/fixtures/logx
  #   exclude 回显；不含 worker.log 中的事件                             退出码 0

  # 按已提取 message 的字面量子串过滤
  logx --contains "connection refused" --json samples/fixtures/logx/app.log
  #   result.contains 为该字面量；只保留 message 含该子串的事件           退出码 0

  # 按已提取 message 的 Go 正则（RE2）过滤；搜索匹配，可用 (?i)
  logx --regex "^connection (refused|reset)" --json samples/fixtures/logx/app.log
  #   result.regex 为原始模式；只保留 message 匹配该正则的事件            退出码 0

  # 静态扫描：命中前后各 1 条事件（按事件计）
  logx -C 1 --contains "connection refused" --json samples/fixtures/logx/app.log
  #   before_context/after_context 为 1；matched 只计直接命中；events 含上下文且带 role  退出码 0

  # 跟随时带上下文：每条命中前后各 1 条事件（禁止无限 follow）
  logx -f -C 1 --contains "connection refused" --idle-timeout 500ms samples/fixtures/logx/app.log
  #   每行 role<TAB>timestamp<TAB>level<TAB>message；追加的命中同样带前后文      退出码 0

  # 标准字段筛选，以及自定义消息字段
  logx --input-format jsonl --level warn --json samples/fixtures/logx-jsonl/app.jsonl
  logx --input-format jsonl --message-field body -q samples/fixtures/logx-jsonl/custom.jsonl

退出码：
  0 成功抽出时间线（含 0 条命中、空目录；-f 因 EOF / --idle-timeout / 信号结束）
  1 读文件/stdin 的其他 I/O 错误
  2 用法错误（未知 flag、缺参数、- 与路径混用、多个 -、--idle-timeout/--timeout 未配 -f、--exclude/--contains/--regex/-A/-B/-C 缺值）
  3 输入无效（空路径、非普通文件、非法 UTF-8、含 NUL、非法 --level/--since/--until/--idle-timeout/--timeout/--exclude、显式空 --contains/--regex、非法 --regex 表达式、上下文取值非法、输入格式或映射取值非法、JSONL 记录无效）
  4 路径不存在
  5 权限不足
  124 -f --timeout 总墙钟到期

`
