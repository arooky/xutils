package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.5、§3）。

const helpHeader = `logx — 文本日志抽事件与时间线

读一份文本日志，抽出带时间戳与级别的事件，可按最低级别或简单时间窗过滤并打时间线。
不是 ELK；不做 Event Log ingest、SQL/Nginx 专用解析或 AI explain。与 linex 分界：linex 数行，logx 抽事件。

用法：
  logx [选项] <file>

`

const helpExamples = `示例：
  # 人类轨时间线
  logx samples/fixtures/logx/app.log
  #   每行 timestamp<TAB>level<TAB>message                               退出码 0

  # 按最低级别过滤并输出 JSON
  logx --level error --json samples/fixtures/logx/app.log
  #   {"tool":"logx","version":"0.1.0","command":"logx","ok":true,...}

退出码：
  0 成功抽出时间线（含 0 条命中）
  1 读文件/stdin 的其他 I/O 错误
  2 用法错误（未知 flag、缺参数、多余参数）
  3 输入无效（空路径、非普通文件、非法 UTF-8、含 NUL、非法 --level/--since/--until）
  4 路径不存在
  5 权限不足

`
