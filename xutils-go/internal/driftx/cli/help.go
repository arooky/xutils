package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `driftx — 本机环境快照与差异

把本机一小撮环境（PATH、常见工具 which、一组环境变量）写成 JSON 快照，比较两份快照，或用当前采集范围对照一份基线。
不是 apply/plan；不是 envx（envx 查一个变量）。check 不写第二份快照，也不修改基线。
--vars-file 只追加用户显式列出的变量，不枚举全环境，也不根据基线扩大采集范围。
快照、JSON 与 verbose 可能包含敏感原值；请只列确实需要的变量。

用法：
  driftx snapshot [选项] <file>
  driftx diff [选项] <left> <right>
  driftx check [选项] <baseline>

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

  # 用当前采集范围对照基线（不写第二份快照；相同 0，有差异 1）
  driftx check env.json
  #   baseline / current / identical；右侧是逻辑 current，不是文件路径

  # 部分基线必须使用采集时匹配的 --scope、--tools-file、--vars-file 与 --probe-version。
  # v1 快照不记录 scope，不会从空数组猜测，也不会升级基线 schema。
  driftx check --scope path env.json
  #   只比较 PATH 与 os/arch                                          退出码 0 或 1

  # 对照时若要比较版本，须显式 --probe-version，并与基线的工具表一致
  driftx check --scope tools --probe-version --tools-file extra.txt env.json
  #   未探测的 version=null 不冒充已知版本；不执行基线里的路径

  # vars.txt 预先写入项目需要的变量名（一行一个，不是赋值）
  driftx snapshot --scope env --vars-file vars.txt env.json
  #   冻结 16 项在前，额外变量精确去重后追加；空值与未设置不同

  # 使用采集时匹配的变量清单对照当前环境，不从基线自动查询额外名
  driftx check --scope env --vars-file vars.txt env.json

变量清单：
  严格 UTF-8，可有开头 BOM；LF/CRLF/CR；忽略空行和 # 整行注释。
  trim 后每行只能是 [A-Za-z_][A-Za-z0-9_]*；拒绝赋值、行内注释与 PATH 的所有大小写变体。
  最大 1 MiB（含 BOM），最多 4096 个有效行（去重前）；空清单合法，显式空路径无效。
  冻结项优先，其余首次出现顺序、Ordinal 精确去重；Windows LookupEnv 本身大小写不敏感，快照键身份不变。
  snapshot/check 即使 env scope 关闭仍校验清单；diff 忽略清单、不读取。
  check 顺序：完整校验基线，再 tools-file、vars-file，之后仅采集一次。

退出码：
  0 成功 / 快照已采集 / 比较范围内无差异
  1 有差异（diff 与 check；仍输出完整结果）
  2 用法错误（未知子命令、未知 flag、缺参数、多余参数、非法 --scope）
  3 输入无效（空路径、非普通文件、非法 JSON、错误 schema、坏变量清单或超界）
  4 文件或父目录不存在（含 --tools-file 与 --vars-file）
  5 权限不足

`
