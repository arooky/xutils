package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.5、§3）。

const helpHeader = `recentx — 在目录及其子目录中查找最近修改的文件

示例：查看当前目录及子目录中最近修改的 5 个文件
  recentx --top 5 .
  默认只看普通文件，不跟随链接。修改时间相同则按路径字节排序。
  时间列以 Z 结尾，表示 UTC。输入日期或时分时按本地时间解释。
  数量建议写 10 或 8。前导零表示八进制，010 为 8，08 无效。

用法：
  recentx [选项] [路径]

`

const helpExamples = `示例：在练习目录运行
  recentx .
  recentx --json --top 3 .
  recentx --zero --top 3 .
  前两条分别输出全部命中和最多三个文件的 JSON 报告。
  第三条只输出路径，每项以 NUL 结尾，单独的 - 写成 ./-。

限制深度、排除 build 目录或按访问时间排序
  recentx --max-depth 1 .
  recentx --exclude build .
  recentx --time atime .

按父目录或扩展名分组
  recentx --group-by directory .
  recentx --group-by extension .

按本地日期查询，含结束日全天。只写时分则查今天，不含终点。
  recentx --since 2026-12-01 --until 2026-12-12 .
  recentx --since 09:00 --until 12:00 .
  跨时区查询时请写带偏移的 RFC3339 时间。

退出码：
  0 扫描成功（含 0 条命中）
  1 深层遍历部分失败（仍输出已发现项）或输出失败
  2 用法错误（--zero 与 JSON 或分组冲突、未知 flag、多余路径、未知 --time、--group-by 缺值、--group=false 与 --group-by 冲突）
  3 输入无效（空路径、非目录、时间区间或文件类型非法、--within/--top/--max-depth/--exclude 非法、未知 --group-by）
  4 顶层路径不存在
  5 顶层路径权限不足

`
