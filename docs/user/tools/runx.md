# runx · 留下命令执行记录

在空的演示目录中进行。确保已安装 Git，`run-demo` 使用新目录名。参数和输出可能含敏感信息。如果还要解释两次运行为什么找到了不同的 Git，请直接看下文“用离线报告解释差异”，在每次运行前采集 PATH 和查找报告。

```sh
runx --out run-demo -- git --version
```

先看 `exit`（Git 的退出码）和 `duration`（耗时）。`stdout` 和 `stderr` 显示字节数。在目录中打开同名文件可读到原始输出，`run.json` 保存报告。

从 0.11.2 起，写入 `--out step/../run-demo` 时会先确认 `step` 是已存在的普通目录。链接、文件或缺失项会使命令在执行前返回 3。若只想保存到当前目录下的新位置，直接写 `--out run-demo` 即可。仍可用 `--out logs/today/run-demo` 一次创建多层目录。

## 查看上次运行的报告

```sh
runx show run-demo
```

只读取已有记录，不会重新执行 Git。查看历史报告成功与原命令是否成功是两个不同结果。

Linux 读取记录时按实际路径进入目录。如果 `step` 是指向 `real/sub` 的目录链接，`runx show step/../run-demo` 读取的是 `real/run-demo`。`output` 和 `compare` 也遵循这个顺序。

从 0.11.1 起，若 `run.json` 中的字符编码损坏，`show`、`output` 和 `compare` 都会返回 3（`invalid_record`）。旧版可能把损坏的字节显示为 � 并继续读取。请从备份恢复整份记录目录。合法的 � 不受影响，stdout 和 stderr 仍可保存任意二进制内容。

## 比较两次运行

再保存一次，使用另一个新目录。后面的比较命令只读目录中的文件。

```sh
runx --out run-next -- git --version
runx compare run-demo run-next
runx compare run-demo run-next --byte-diff
runx compare run-demo run-next --text-diff --json
```

先看“一致”或“有差异”。命令、参数、退出状态、stdout 或 stderr 的原始内容不同会返回 1。即使字节数相同，也可能有差异。仅耗时变化返回 0。记录里的非零退出、超时或取消作为历史状态比较。比较本身失败会返回 2、3、4、5 或 10。脚本可以读取 `result.equal`，差异时仍有比较结果，工具错误时 `result` 为 null。

要知道从哪个字节开始不同，用 `--byte-diff`。stdout 和 stderr 分开计数，从 0 开始，与 `runx output --offset` 一致。即使是二进制或差异在 65536 字节以后也能定位。两边开头完全一致但一边先结束时，偏移就是短流的字节数。比较不会显示命令、参数值或输出正文。

要同时看行号和偏移，可以合用两个选项。

```sh
runx compare run-demo run-next --byte-diff --text-diff --json
```

脚本分别读取 `result.stdout.byte_diff.first_changed_offset` 和 `result.stderr.byte_diff.first_changed_offset`。相同为 null，数字 0 表示第一个字节就不同。没加 `--byte-diff` 时没有 `byte_diff` 字段。`--text-diff` 只在每路前 65536 字节内找首个不同的行，行号从 1 开始。前缀相同或含 NUL、无效 UTF-8 时，仍可用字节偏移定位。

## 核对命令的运行位置

使用新目录。`--context` 会把工作目录、平台和可用的可执行文件路径写入记录。路径可能包含用户名或项目名，分享前请检查。

```sh
runx --context --out run-here -- git --version
runx show run-here -v
runx compare run-demo run-here --json
```

`process_image` 表示启动后观察到的进程映像，脚本可能显示解释器。`explicit_path` 仅由命令中写明的路径推断。短进程已退出、访问受限或使用 `--dry-run` 时可能只能推断，无法判断则显示 `unavailable`。未启用时没有 `context` 字段。

比较只显示变化和路径依据，隐藏具体路径。上例第一份记录未采集上下文，因此变化项为 null。两份都采集时，目录、平台或同一依据的路径可逐项比较。仅上下文变化仍返回 0。时长为负、字段重复或状态冲突的历史记录会报 `invalid_record` 并返回 3。

## 用离线报告解释差异

这个练习可以单独运行。需要 Git、[driftx](driftx.md) 和 [whichx](whichx.md)。在新的私有空目录中操作，重定向会覆盖同名文件。用 Bash 或 PowerShell 7.4 及以上版本保留 UTF-8 输出。每次先采集 PATH 和命令查找结果，再用 `--context` 记录实际运行。快照和查找报告必须由当时的环境生成。

先在第一个环境中运行以下三条命令。

```sh
driftx snapshot --scope path before-path.json
whichx --json -a git > left.json
runx --context --out run-left -- git --version
```

再在另一个环境中进入同一目录运行以下命令。用同一个环境练习时，两次结果通常一致。

```sh
driftx snapshot --scope path after-path.json
whichx --json -a git > right.json
runx --context --out run-right -- git --version
```

确认两次采集均成功后生成差异报告。Driftx 返回 0 表示一致，返回 1 表示有差异，两者都能继续比较。若报告生成失败，先解决错误。

```sh
driftx diff --scope path --json before-path.json after-path.json > delta.json
runx compare run-left run-right --drift-report delta.json
runx compare run-left run-right --which-before left.json --which-after right.json --drift-report delta.json --byte-diff --json
```

在 `result.diagnostics.drift` 看 PATH 是仅调整顺序，还是有条目增减。上游若另有工具或环境变量比较，Runx 也会显示变化条数，未比较的范围为 null。若 `env_state_only` 为 true，原值是否一致无法确定。`scope_gaps` 提醒你哪些类别缺少采集依据。

在 `result.diagnostics.resolution` 看是否选中了不同的路径。两边的 `path_index` 从 1 开始，`matches_recorded_path` 表示查找路径和执行记录中的路径是否逐字相同。未找到、未用 `--context` 或当时未能取得路径时，此项为 null。即使在 Windows 上，`dotnet.EXE` 和 `dotnet.exe` 也会判为拼写不同。脚本解释器、符号链接或采集时间不同也可能导致路径不一致，报告不能证明当时执行的文件身份。

Runx 不会自行采集或重跑命令，环境和查找结果不影响执行记录比较的退出码。每份报告最多 1 MiB，须为单份 UTF-8 JSON 对象。查找报告须成对提供，查询名必须与对应记录的第一个参数完全一致。单独使用 Driftx 报告无需提供查找报告。报告无效返回 3，找不到返回 4。诊断只显示变化和数量，原始报告仍可能含路径和环境变量原值，请妥善保管。

## 目录未完成写入时

请在可信本地目录中保存记录。占用中的目录会拒绝另一次写入。若发现 `.runx-incomplete`，可能仍在写入，也可能上次执行中断。不要手动删除标记或据旧报告判断新结果。先检查进程、两路文件和实际副作用。需要保留现场时改用新目录，确认可以覆盖后再运行可恢复原目录。

新记录在读取前会校验两路完整内容，即使只请求一小段。旧版 v1 缺少摘要，只能验证长度，`runx compare run-demo run-next -v` 可查看版本。摘要无法证明记录的来源。

比较 v2 记录时，Runx 在校验过程中定位差异。即使第一个字节已经不同，也会检查尾部和另一条流。校验失败时没有可用的偏移或行号。

## 使用提示

先用 `--dry-run` 核对命令和参数。即使没有启动子命令，`--env --json` 也会在这次的标准输出中包含环境变量原值。`-v --env` 的人类输出只给出变量数量。`run.json` 和 `show` 不包含这份环境快照。分享前也要检查命令参数和保存的两路输出。

如果 `--out` 提示最终记录超过 1 MiB，命令已经执行。先核对输出和实际副作用，再决定是否重试，旧记录不能代表这一次。

不要把真实密码写进参数。要判断命令实际运行了哪个文件，需要单独的执行证据，不能只看记录里的命令名。

[完整参数、结果与退出码](../../tools/runx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)

## 用文件传入参数

将参数写入 `args.rsp`，在命令行用 `@args.rsp` 读取。嵌套的文件名也从当前工作目录查找。Unix 先进入链接指向的目录再处理 `..`。命令行的 `--` 之后全部传递给子命令，不展开其中的 `@`。响应文件解析失败不会创建记录或启动子命令。

一次命令的响应文件合计最多 8 MiB、65,536 个分词、4,096 次引用。重复引用也计入，超限返回 2。遇到限制时可去掉重复引用、缩短清单或分批运行。
