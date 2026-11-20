package cli

// 帮助文本常量：就近维护（对齐 conventions §14.2「示例即契约」的就近原则）。
// §2.4 的示例即 --help 内嵌示例（含 v0.2 的 --exclude / -x），每条都有对应测试（文档 §8.5）。

// helpHeader 是 --help 顶部：一句话描述 + USAGE。
const helpHeader = `sizex — 目录/文件体积统计器（du -sh 的现代、干净、可管道版）

统计一个或多个路径占用的逻辑字节数（apparent size），输出人类可读汇总或 JSON。
加 --allocated（或别名 --disk-usage）则人类轨改为磁盘占用；JSON 始终同时给出 bytes 与 allocated_bytes。
加 --dedupe-hardlinks 则同一硬链接只计一次体积（缺省仍各自累计）；JSON 始终含 hardlinks_deduped。
加 --jobs n（n≥1，缺省 1）并行遍历目录，结果与串行一致。
加 --top-files N 在同一次扫描中定位最大的普通文件；--top-by bytes|allocated 指定榜单排序指标。
榜单遍历不受 --max-depth 展示深度限制，--sort 与 --allocated 不改变其排序指标。
只读，不修改任何系统状态；stdout 只放结果数据，警告/进度写 stderr。

用法：
  sizex [选项] [路径...]

  省略路径时统计当前目录 "."；可给定多个路径，逐个统计。
  单独一个 "-" 从 stdin 逐行读路径（UTF-8，空行跳过）；与位置路径混用为用法错误。
  --read0 仅在此时把记录终止符改为 NUL（记录内换行、回车和空格原样保留）；没有 "-" 时传入为用法错误。

`

// helpExamples 是 --help 示例段（示例即契约，文档 §2.4，每条都有对应结构断言测试）。
// 命令行保留真实可跑的形式（指向 samples/fixtures/tree）；内嵌的预期输出以 <...> 占位示意，
// 不再写死具体字节数（D6）：实际大小随夹具内容与平台行尾（CRLF/LF）而变，写死会造成误导。
// 示例输出行中 size 与路径之间是真实 TAB（与实际人类轨输出一致，golden 已冻结 TAB）。
const helpExamples = `示例：
  # 人类可读默认（du -sh 姿势；size 与路径以 TAB 分隔，顶层行在首）
  sizex samples/fixtures/tree
  #   <总大小>	samples/fixtures/tree                       退出码 0

  # 精确整数字节（--bytes 输出整数而非人类可读单位）
  sizex --bytes samples/fixtures/tree
  #   <总字节数>	samples/fixtures/tree                       退出码 0

  # 展开一层子目录并按体积降序（-d 1 出 children，-s 按 bytes 降序）
  sizex --max-depth 1 --sort samples/fixtures/tree
  #   <总大小>	samples/fixtures/tree
  #   <子目录大小>	samples/fixtures/tree/<子目录>     …（按降序）  退出码 0

  # JSON 机器轨（envelope 顶层单数 result 对象包裹 paths 数组）
  sizex --json samples/fixtures/tree
  #   {"tool":"sizex",...,"ok":true,"result":{"paths":[{...}]},"error":null}   退出码 0

  # 排除 node_modules 和 .git 目录
  sizex --exclude node_modules --exclude .git -d 1 .

  # 只统计当前文件系统，不跨挂载点
  sizex -x -d 2 /home

  # 人类轨按磁盘占用打印精确整数（canonical --allocated；--disk-usage 等价）
  sizex --allocated --bytes samples/fixtures/tree

  # 硬链接去重（缺省仍各自累计；人类轨仍只打印总字节）
  sizex --dedupe-hardlinks --bytes samples/fixtures/tree

  # stdin 批处理（单独 -；合成一份结果，与多路径相同；--json 仍单个 envelope）
  echo samples/fixtures/tree | sizex -

  # 并行遍历（缺省 --jobs 1 与串行兼容；结果与 --jobs 1 一致）
  sizex --jobs 4 samples/fixtures/tree

  # NUL 记录（--read0 仅与单独 - 同用；末尾有没有 NUL 都算一条记录）
  printf 'samples/fixtures/tree\0' | sizex --read0 -

  # 定位逻辑大小最大的十个普通文件（同次统计，不受目录展示深度限制）
  sizex --top-files 10 samples/fixtures/tree

  # 按磁盘占用列出前五个文件，输出两种精确大小的 JSON
  sizex --top-files 5 --top-by allocated --json samples/fixtures/tree

  （以上 <...> 为示意：实际大小随夹具内容、平台行尾与文件系统簇大小而变，精确值以真实运行为准。）

退出码：
  0 成功 · 1 部分失败（深层子项被跳过）· 2 用法错误 · 3 输入无效
  4 顶层路径不存在 · 5 顶层路径无权限

`
