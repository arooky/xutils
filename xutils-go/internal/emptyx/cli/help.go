package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `emptyx — 空文件与空目录检查器

检查用户指定路径下的零字节文件与空目录并列出。默认只读、不删除。
不统计体积（sizex），不读文本做行统计（linex）。

用法：
  emptyx [选项] [路径...]

`

const helpExamples = `示例：
  # 扫描仓库夹具树（该夹具无空项，stdout 空仍为成功）
  emptyx samples/fixtures/tree
  #   stdout 空                                                        退出码 0

  # JSON 机器轨
  emptyx --json samples/fixtures/tree
  #   {"tool":"emptyx","version":"0.4.2","command":"emptyx","ok":true,...}

  # 只列零字节文件
  emptyx --kind file samples/fixtures/tree
  #   stdout 空                                                        退出码 0

  # 仅顶层（相对根深度 0）
  emptyx --max-depth 0 samples/fixtures/tree
  #   stdout 空                                                        退出码 0

  # 排除名为 build 的目录及其内容
  emptyx --exclude build samples/fixtures/tree
  #   stdout 空                                                        退出码 0

  # 跟随目录符号链接 / junction（该夹具无目录链接，stdout 空仍为成功）
  emptyx -L samples/fixtures/tree
  #   stdout 空                                                        退出码 0

退出码：
  0 扫描成功（含 0 条空项）
  1 深层遍历部分失败（含祖先环 symlink_loop；仍输出已发现项）
  2 用法错误（未知 flag、非法 --kind）
  3 输入无效（空路径、--max-depth/--exclude 非法）
  4 顶层路径不存在
  5 顶层路径权限不足

`
