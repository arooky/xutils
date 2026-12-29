package cli

func helpForCommand(command string) (string, string) {
	switch command {
	case "verify":
		return `driftx verify — 只读核对项目环境要求

用法：driftx verify [选项] <requirements.json>

默认不执行工具。按名称查找工具，变量只检查 unset、empty、nonempty，
PATH 条目检查 present 或 absent。规则文件为 UTF-8 JSON，最多 1 MiB、4096 项。
`, `示例：
  # 将以下对象保存为 requirements.json
  # {"schema":"driftx.requirements.v1","tools":[{"name":"git"}],"env":[{"name":"CI","state":"nonempty"}]}
  driftx verify requirements.json
  driftx verify --json requirements.json

内置工具可增加 version，须与版本输出首个非空行完全相同。
信任 PATH 中的工具后才加 --probe-version，每项最多 1 秒。未探测的版本按未满足处理。
-q 只列未满足项。报告不显示变量原值、PATH 条目、工具位置或版本原文。
退出码：0 全部满足，1 未满足或无法确认，2 用法错误，3 文件或规则无效，4 文件不存在，5 权限不足。
`
	case "snapshot":
		return `driftx snapshot — 保存当前环境快照

用法：driftx snapshot [选项] <file>
默认采集 PATH、常用工具位置和选定环境变量。只保存到新文件。
已有文件或链接时，预览与写入都返回 3，请换用新文件名。
--dry-run 预览时不写入，也不预留文件名。--probe-version 才执行工具版本查询，每工具最多1秒。
默认只记录变量状态，两个非空值之间的变化不会报告。--env-state-only 仍可用。
只有 --env-values 才采集变量原值，快照、预览和 JSON 都可能含有秘密。
主机名、所选 PATH 与工具信息仍可见。只采集必要变量并妥善保存。
文件不存在时检查父目录；权限不足时选择可写位置。清单为UTF-8，每行一个名称。

`, `示例：
  # 各例独立运行，请在不同的私有空目录中试用
  driftx snapshot --scope path env.json
  driftx snapshot --scope tools --probe-version env.json
  # extra.txt 每行一个工具名；vars.txt 每行一个变量名
  driftx snapshot --scope tools --tools-file extra.txt env.json
  driftx snapshot --scope env --vars-file vars.txt env.json
  driftx snapshot --scope env --env-state-only states.json

默认范围：path,tools,env。--scope 可重复或逗号分隔。
用 --tools-file 追加工具名，用 --vars-file 追加变量名；变量清单最多1MiB、4096有效行。
变量清单不接受赋值或PATH；PATH通过 --scope path 采集。
`
	case "diff":
		return `driftx diff — 比较两份已保存的快照

用法：driftx diff [选项] <left> <right>
退出码：无差异0，有差异1；两者都有完整结果。默认人读显示变化名称，-v显示原值。
遇到状态快照或加 --env-state-only 时，双方变量只比较状态，原值不显示。
v1 空数组无法确认采集范围，只有一侧记录不代表另一侧不存在。
先用 snapshot 分别生成 before.json 和 after.json；文件不存在时检查路径，格式错误时重新采集。

`, `示例：
  driftx diff before.json after.json
  driftx diff --scope path before.json after.json
  driftx diff --scope env --env-state-only before.json after.json

--scope 选择比较范围，系统与架构始终比较。--json 适合脚本读取结果。
`
	case "check":
		return `driftx check — 判断当前环境是否偏离基线

用法：driftx check [选项] <baseline>
退出码：无差异0，有差异1。基线保持只读，当前环境只采集一次。
v2 状态基线可用 --use-snapshot-scope 复用范围与名单，仅比较工具位置，不执行版本探测。
普通检查部分基线必须使用采集时匹配的 --scope、清单与 --probe-version；快照不会从空数组猜测采集范围。
先用 snapshot 保存 env.json；基线格式错误时重新采集，工具探测超时显示未知版本。
--diagnostics 可解释未采集与版本未知。PATH 模式须与基线一致。
JSON和详细输出可能包含变量原值，请妥善处理。
状态基线自动隐藏现场变量原值。旧基线可加 --env-state-only 只比较状态。

`, `示例：
  driftx check env.json
  driftx check --scope path env.json
  # 使用保存基线时相同的清单
  driftx check --scope tools --probe-version --tools-file extra.txt env.json
  driftx check --scope env --vars-file vars.txt env.json
  # 先保存仅含变量状态的 states.json
  driftx check --scope env states.json
  driftx check --use-snapshot-scope states.json

复用范围不能与 --scope、--tools-file、--vars-file、--native-path 或 --probe-version 同用。
普通检查用 --tools-file 或 --vars-file 指定与采集时相同的清单，避免将采集设置变化误认为环境变化。
`
	default:
		return `driftx — 保存环境快照并检查变化

示例：保存并核对 PATH
  # 在私有空目录运行。同名文件或链接已存在时请换新文件名，快照可能包含个人路径。
  driftx snapshot --scope path env.json
  driftx check --scope path env.json
  没有变化返回 0，发现差异返回 1。请使用相同的采集范围。

用法：
  driftx snapshot [选项] <file>      保存当前环境
  driftx diff [选项] <left> <right> 比较两份快照
  driftx check [选项] <baseline>    对照当前环境
  driftx verify [选项] <requirements.json>  只读核对项目环境要求

默认采集 PATH、常用工具位置和选定环境变量；--scope 可缩小范围。
使用原值快照时，JSON 和详细输出可能包含变量原值，请妥善保存。
snapshot 默认只记录变量状态，--env-values 才采集变量原值。
旧快照比较时可用 --env-state-only 隐藏变量原值。主机名、所选 PATH 与工具信息仍可见。
用 driftx snapshot --help、driftx diff --help、driftx check --help 或 driftx verify --help 查看任务选项。

`, `示例：保存默认范围（请另选私有空目录，保留上面的快照）
  driftx snapshot env.json
  driftx check env.json

退出码：diff/check 无差异0，有差异1；错误诊断写入标准错误。
补全：driftx --completion bash（也支持 zsh、pwsh），将输出脚本加载到对应shell。
`
	}
}
