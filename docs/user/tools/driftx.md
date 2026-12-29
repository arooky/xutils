# 用 driftx 查出环境里发生了什么变化

同一条命令昨天还能运行，今天却找不到了。没有旧基线时，先用 [driftx verify](#不生成快照直接核对项目要求) 核对项目当前的要求。它不能恢复昨天的状态。已有旧快照时，可以直接比较。需要为将来留基线时，在环境正常的终端保存一份。

## 记录并比较 PATH

在私有目录中选一个新文件名。快照可能含有个人目录名。只检查 `path` 时不会启动程序探测版本。

```sh
driftx snapshot --scope path paths.json
```

在要排查的终端进入同一目录，读取刚才的文件。

```sh
driftx check --scope path paths.json
```

`identical true` 且退出码为 0 表示所选范围一致。有差异时返回 1。比较不会覆盖基线。即使只有目录顺序改变，首选程序也可能变化。用 [whichx](whichx.md) 核对候选，另用 [runx](runx.md#用离线报告解释差异) 对照实际结果。

快照里的 `path` 是目录数组，不能直接作为 `whichx --env` 的原始字符串。只有 PATH 快照时，无法判断当时运行了哪个文件。

**从 0.12.0 起，`snapshot` 只新建文件。** 如果 `paths.json` 已存在，或它是文件链接（包括断链），保存和预览都会返回 3。JSON 中的 `error.code` 为 `snapshot_conflict`。旧文件、链接及链接指向的内容都会保留。

重复采集时换一个名字，例如 `paths-next.json`。旧脚本若一直写同一个文件，请每次指定新路径，确认保存成功后再用新路径执行 `check`。需要和旧快照比较时，使用 `driftx diff --scope path paths.json paths-next.json`。

- 预演可用 `driftx snapshot --dry-run --scope path paths-next.json`。预览会检查同名冲突，不会测试实际写入权限，也不预留文件名。写入时若已有其他程序占用这个名字，仍需改名。
- 使用自己管理的目录。Linux 按目录链接的实际目标处理后面的 `..`。挂载盘如果不支持禁止覆盖的重命名，程序会尝试用硬链接保存。两种操作都不支持时，请换用本地目录。

[只比较变量有没有设置](#只记录变量是否设置)时无需保存原值。没有旧快照，也可以[直接核对项目要求](#不生成快照直接核对项目要求)。

## 追加检查的工具

先在当前目录准备 UTF-8 文件 `tools.txt`，每行一个程序名，再运行 `driftx snapshot --scope tools --tools-file tools.txt tools.json`。请确保 `tools.json` 尚不存在。空文件表示只检查默认名单。

显式传入空路径会返回 3，快照保持不变。请检查脚本中存放清单路径的变量。只需默认名单时可以省略 `--tools-file`。

## 只记录变量是否设置

**从 0.13.0 起，采集环境变量时默认只保存状态。** 在私有空目录中运行以下命令。第一条保存常用变量的状态，第二条对照当前终端。

```sh
driftx snapshot --scope env states.json
driftx check --scope env states.json
```

快照只为每个变量记录名称和三种状态之一。未设置为 `unset`，空字符串为 `empty`，非空为 `nonempty`。两个非空值之间的变化不会报告，也不保存值的摘要。若需额外检查自己的变量，可在两条命令中都加 `--vars-file vars.txt`，每行一个变量名，无需填写值。默认的 16 个变量依然会被检查。

`diff` 或 `check` 读到状态快照时自动对双方变量隐藏原值。已有两份旧快照时也可以这样比较，原文件仍含原值，须继续妥善保管。

```sh
driftx diff --scope env --env-state-only before.json after.json
```

退出 0 只表示选中记录的状态和系统、架构一致。变量未记录与查询后未设置有区别，名单不同会返回 1。JSON 中 `env_comparison` 为 `state_only`，`scope_gaps` 标记缺少采集记录的类别。读取状态快照需要 0.9.0 或更新版本。

**可见范围**依然包含主机名和采集时间。若省略 `--scope env`，还会记录 PATH 和工具位置。显式开启版本探测时，工具可能读取环境并在版本首行输出敏感内容。请按需缩小采集范围。

## 确实需要检查变量值变化时

只有需要区分两个非空值时才保存原值。在可信的私有目录使用新文件名。

```sh
driftx snapshot --scope env --env-values private.json
driftx check --scope env private.json
```

`--env-values` 只用于 `snapshot`，不能与 `--env-state-only` 同用。它会保存默认名单和追加名单中变量的原值，预览和 JSON 也可能显示这些值。请勿上传文件或把结果写入公共日志。已有 v1 原值基线仍能检出非空值变化，比较时的 JSON 和详细输出可能包含原值。状态快照没有原值，不能事后恢复。

## 沿用快照里的变量和工具名单

先把要追加的变量名逐行写入 vars.txt，只写名称。以下命令在私有目录执行，请为快照选择尚未使用的文件名。

```sh
driftx snapshot --scope env --env-state-only --vars-file vars.txt states.json
driftx check --use-snapshot-scope states.json
```

第二条只查询这份快照记录的变量，不需要原清单。无论详细模式还是 JSON 报告，都只比较未设置、空、非空三种状态。密码从一个非空值换成另一个非空值不会产生差异。

如果 v2 基线还包括工具，命令只查找记录的工具名、比较位置，不启动工具或核验版本。输出可能包含工具路径、PATH 和主机名等个人信息。遇到旧 v2 的 PATH 拆分方式未知，可加 --diagnostics 查看说明。

这个选项不与 --scope、--tools-file、--vars-file、--probe-version 或 --native-path 同用。v1 没有范围，复用时返回 3。可继续用普通 check 和原采集参数，或重新生成状态快照。遇到重复 JSON 成员、大小写不符的快照字段、状态记录混入原值等情况也应重新生成。[机器输出契约](../../schemas/driftx-output.schema.json)

## 不生成快照，直接核对项目要求

在项目中保存 UTF-8 文件 `requirements.json`。下面要求能找到 git、变量 CI 非空，并且 PATH 不含过期的构建目录。把 `/opt/build/old` 换成要排查的 PATH 条目。Windows 路径在 JSON 字符串中可用正斜杠。

```json
{
  "schema": "driftx.requirements.v1",
  "tools": [{"name": "git"}],
  "env": [{"name": "CI", "state": "nonempty"}],
  "path": [{"entry": "/opt/build/old", "state": "absent"}]
}
```

```sh
driftx verify requirements.json
driftx verify --json requirements.json
```

默认仅查找工具，不执行命令，也不修改环境。变量可要求 `unset`、`empty` 或 `nonempty`，PATH 可要求 `present` 或 `absent`。PATH 检查只看条目，不验证目录是否存在。三类都可省略，合计至少一项，最多 4096 项。规则文件最多 1 MiB，不接受重复字段、重复条件、额外字段或空值 null。

返回 0 表示全部满足，1 表示有未满足或无法确认的要求，3 表示文件或规则无效。`-q` 只列失败项。报告不列出变量值、PATH 内容、工具位置或版本原文。按类别和序号找回规则，`path[1]` 对应第一个 PATH 条件。

只查工具是否可用时，可写 `{"name":"custom"}`。只有 `git`、`go`、`python`、`python3`、`node`、`dotnet`、`cmake`、`gcc`、`docker`、`pwsh` 支持版本条件。给 `custom` 加 `version` 会使整份规则无效，返回 3 和 `invalid_requirements`。

如需锁定 git 版本，把工具项改为 `{"name":"git","version":"git version 2.50.0"}`，按实际要求替换完整首行。找到 git 后，默认仍不会探测版本。确认 PATH 和对应程序可信后，再显式运行以下命令。

```sh
driftx verify --probe-version requirements.json
```

只对有版本条件的工具执行固定查询，每个最多 1 秒。版本按首个非空输出行精确比较，不支持范围。规则文件无权提供程序路径或自定义参数。探测子进程仍可读取本机环境。

返回 1 时，加 `--json` 查看 `result.checks` 中每一项的 `status`。例如，`tool_not_found` 表示当前 PATH 中没找到程序，`version_not_probed` 表示未启用探测，`version_timeout` 表示探测超时，`version_mismatch` 表示取得的版本行与要求不同。用 `driftx verify --help` 查看参数和退出码。

## 使用提示

沿用采集时的范围和清单。旧快照中的空数组无法说明当初是否采集了这一类。开启版本探测会运行找到的程序。默认保留旧的拆分规则。Windows 引号内含分号或 Unix 路径带有效空格时，请在新建快照与核对时都加 `--native-path`，可同时加 `--diagnostics` 查看原因。旧快照中已丢失的字符不能还原。也可以用 [envx](envx.md) 核对。
