package cli

// 帮助文本：一句话定位 + 默认行为 + 用法 + 示例即契约 + 退出码层次（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `emptyx — 查找零字节文件与空目录

示例：只读扫描当前目录及子目录，不删除文件
  emptyx --kind file .
  emptyx --kind dir --exclude build .
  第一条找零字节文件，第二条找空目录并跳过各层的 build 目录。
  每行显示类型和路径。

省略路径时扫描当前目录 . 并递归子目录；默认不跟随目录链接（-L 才进入目标）。
没有找到空项仍算成功，退出码 0。

用法：
  emptyx [选项] [路径...]

`

const helpExamples = `示例：
  # --exclude 可重复。排除的目录不进入，也不列出。
  # 机器轨：同一结果以 JSON 输出
  emptyx --json --kind file .
  #   单个 JSON envelope，result.items 列出命中项

  # 只看顶层
  emptyx --max-depth 0 .

  # 只输出路径（每行一个）
  emptyx -q --kind dir .

  # 供按 NUL 分隔路径的程序读取，文件名中的换行原样保留，单独的 - 写作 ./-
  emptyx -0 --kind file .

退出码：
  0  扫描成功（含 0 条空项）
  1  输出失败或深层遍历部分失败（含 -L 祖先环，仍输出已发现项）
  2  用法错误（未知选项、非法 --kind、选项缺值、--zero 与 --json 同用）
  3  输入无效（空路径、非法 --max-depth / --exclude）
  4  顶层路径不存在
  5  顶层路径权限不足

完整规则见 docs/tools/emptyx.md。
`
