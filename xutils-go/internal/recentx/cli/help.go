package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.5、§3）。

const helpHeader = `recentx — 按所选时间戳列出目录树里最近变化的文件

列出用户指定目录下按最后写入（缺省）、访问或 inode/创建时间最近变化的普通文件。
只读，不跟随链接。不是 find 全家桶，不做 git（gitrecent），不比较两个文件谁新（newerx）。

用法：
  recentx [选项] [路径]

`

const helpExamples = `示例：
  # 列出夹具树中按 mtime 最近的文件
  recentx samples/fixtures/tree
  #   每行 mtime<TAB>path，新→旧                                        退出码 0

  # JSON 机器轨，最多 3 条
  recentx --json --top 3 samples/fixtures/tree
  #   {"tool":"recentx","version":"0.5.1","command":"recentx","ok":true,...}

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

退出码：
  0 扫描成功（含 0 条命中）
  1 深层遍历部分失败（仍输出已发现项）
  2 用法错误（未知 flag、多余路径、未知 --time、--group-by 缺值、--group=false 与 --group-by 冲突）
  3 输入无效（空路径、非目录、--within/--top/--max-depth/--exclude 非法、未知 --group-by）
  4 顶层路径不存在
  5 顶层路径权限不足

`
