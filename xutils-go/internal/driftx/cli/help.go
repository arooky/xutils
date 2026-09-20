package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `driftx — 本机环境快照与差异

把本机一小撮环境（PATH、常见工具 which、一组环境变量）写成 JSON 快照，并比较两份快照。
不是 apply/plan；不是 envx（envx 查一个变量）。

用法：
  driftx snapshot [选项] <file>
  driftx diff [选项] <left> <right>

`

const helpExamples = `示例：
  # 把本机 PATH、常见工具 which、一组环境变量写成 JSON
  driftx snapshot env.json
  #   file / written true / os / path / tools / env 摘要              退出码 0

  # 比较两份快照（无差异退出 0，有差异退出 1）
  driftx diff before.json after.json
  #   identical true|false

  # 只采集 PATH（--scope 可重复或逗号分隔；缺省 path,tools,env）
  driftx snapshot --scope path env.json
  #   tools 0/0 found；env 0/0 set                                    退出码 0

  # 只比较 PATH（忽略工具 which 与环境变量差异）
  driftx diff --scope path before.json after.json
  #   仅 PATH 与 os/arch 计入 identical

  # 对已找到的冻结工具只读探测版本首行（缺省关，遵守不成对 --no-xxx）
  driftx snapshot --scope tools --probe-version env.json
  #   found=true 则 version 为首行；失败或未找到为 null     退出码 0

  # 从文件追加额外工具名（冻结 10 项仍在前；缺省不加）
  driftx snapshot --scope tools --tools-file extra.txt env.json
  #   空行与 # 注释跳过；文件不存在退出 4                  退出码 0

退出码：
  0 成功 / 快照已采集 / 两份快照无差异
  1 有差异（仅 diff）
  2 用法错误（未知子命令、未知 flag、缺参数、多余参数、非法 --scope）
  3 输入无效（空路径、目录、非法 JSON、错误 schema）
  4 文件或父目录不存在（含 --tools-file）
  5 权限不足

`
