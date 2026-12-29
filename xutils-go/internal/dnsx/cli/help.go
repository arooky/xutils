package cli

const helpHeader = `dnsx — 查询 DNS 记录并检查解析结果

示例：查询本机地址
  # 使用系统解析器，可能访问 DNS。结果取决于本机配置。
  dnsx localhost
  dnsx --json localhost
  返回地址说明名字能解析，服务能否连接还需另查。

用法：
  dnsx [选项] <name>
  dnsx [选项] -

查询指定名字，默认A与AAAA；--type可选择MX、TXT、NS、CNAME、PTR或SOA。
默认使用系统解析器；--server可指定服务器，省略端口时使用53。
--repeat检查连续查询是否一致；--compare-system比较系统与指定服务器的记录。
两份空结果也一致。要确认取得地址，请检查 A 或 AAAA 记录。
位置参数 - 从stdin每行读取一个名字。先校验全部输入，再查询；保留重复项与输入顺序。

`

const helpExamples = `更多示例：
  # 只查询IPv4地址
  dnsx --type A localhost

  # 已在127.0.0.1:53准备DNS服务时，查询并显示记录TTL秒数
  dnsx --server 127.0.0.1 --ttl localhost
  # 使用同一个本地 DNS 服务，重复查询并检查记录是否一致
  dnsx --server 127.0.0.1 --repeat 2 localhost

  # stdin清单每行一个名字；最多4个名字同时查询，结果仍按输入顺序
  printf 'localhost\nlocalhost\n' | dnsx --jobs 4 --type A -

比较结果：一致退出0，不一致退出1。单次查询名字不存在退出4，查询超时退出124。
超时时检查名字、服务器地址或 --timeout。重复查询共用这份时间预算，到期后停止查询。
--repeat 分开报告记录是否一致、已完成轮数和其中有记录的轮数（JSON 的 with_records）。
空应答算完成。timeout 表示超时，not_started 表示未开始，均不算完成。
未全部完成时 match 为 false，不能据此断言记录有差异。
指定服务器的应答截断时会改用 TCP 查询一次，仍截断则查询失败，退出 1。
输入错误会指出行号；修正后可重新提交清单。-q只显示记录值或比较判断。
用 dnsx --completion bash 生成补全脚本；也支持zsh与pwsh，需加载到对应shell。

退出码：
  0 查询成功；比较或重复查询的记录一致；批量全部成功
  1 无记录、查询失败、比较不一致或输入/输出错误（io_error）
  2 用法错误（未知选项、缺参数或选项冲突）
  3 输入无效（名字、选项值或stdin清单无法解析）
  4 名字不存在（NXDOMAIN）
  124 查询超时（批量每个名字各自计时；重复查询共用一份预算）
  130 收到中断信号SIGINT（Windows Ctrl+C/Ctrl+Break）
  143 收到终止信号SIGTERM（Unix）
批量查询结果按124 > 1 > 4 > 0聚合；中断停止派发，只保留已发布的连续前缀。
stdout断管返回1并诊断io_error；发布开始后不追加另一份JSON结果。
`
