package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.5、§3）。

const helpHeader = `recentx — 按所选时间戳列出目录树里最近变化的文件

示例：查看当前目录及子目录中最近修改的 5 个文件
  recentx --top 5 .
  按修改时间从新到旧显示时间和路径。只读扫描普通文件，不跟随链接。
  需要查访问时间或 inode 变更时间或创建时间时，用 --time 选择。

用法：
  recentx [选项] [路径]

`

const helpExamples = `示例：
  # 以下示例请将 samples/fixtures/tree 换成自己的目录。先按修改时间列出最近的文件
  recentx samples/fixtures/tree
  #   每行 mtime<TAB>path，新→旧                                        退出码 0

  # JSON 机器轨，最多 3 条
  recentx --json --top 3 samples/fixtures/tree
  #   {"tool":"recentx","version":"0.7.2","command":"recentx","ok":true,...}

  # 只下到相对根深度 1
  recentx --max-depth 1 samples/fixtures/tree
  #   仅深度 ≤ 1 的普通文件                                              退出码 0

  # 排除名为 build 的目录及其内容
  recentx --exclude build samples/fixtures/tree
  #   输出不含 build 子树                                                退出码 0

  # 按父目录聚合
  recentx --group samples/fixtures/tree
  #   每个目录一块（目录路径一行，其下 mtime<TAB>基名）                    退出码 0

  # 按 atime 排序
  recentx --time atime samples/fixtures/tree
  #   每行 atime<TAB>path，新→旧                                          退出码 0

  # 按扩展名聚合（app.tar.gz 归入 .gz，组内是完整路径）
  recentx --group-by extension samples/fixtures/tree
  #   标题为 .cpp / .hpp / .md / .gz 等                                   退出码 0

  # 显式按父目录聚合（人类轨与单独 --group 相同）
  recentx --group-by directory samples/fixtures/tree
  #   每个目录一块（目录路径一行，其下 mtime<TAB>基名）                    退出码 0

  # 为脚本输出最多三个完整路径，每项以 NUL 结尾，单独的 - 写成 ./-
  recentx --zero --top 3 samples/fixtures/tree

  # 查询 12 月 1 日到 12 日，含结束日期全天
  recentx --since 2026-12-01 --until 2026-12-12 .
  # 今天本地 09:00 起，到 12:00 之前
  recentx --since 09:00 --until 12:00 --type file .

退出码：
  0 扫描成功（含 0 条命中）
  1 深层遍历部分失败（仍输出已发现项）或输出失败
  2 用法错误（--zero 与 JSON 或分组冲突、未知 flag、多余路径、未知 --time、--group-by 缺值、--group=false 与 --group-by 冲突）
  3 输入无效（空路径、非目录、时间区间或文件类型非法、--within/--top/--max-depth/--exclude 非法、未知 --group-by）
  4 顶层路径不存在
  5 顶层路径权限不足

`
