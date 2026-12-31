# 用 runx 保存一次运行的输出和退出码

先用 `runx -h` 查看简明帮助。确认 `runx` 在 PATH 中，可先预览，再运行一次版本查询。完整参考见 `runx --help`。

```sh
runx --dry-run -- runx --version
runx -- runx --version
```

构建失败后想看完整输出，可以让 `runx` 保存运行记录。先在私有目录里用本机 Git 演示。选择新的 `run-demo` 目录名，命令参数和输出可能含有敏感信息。

```sh
runx --out run-demo -- git --version
```

| 看哪里 | 如何理解 |
| --- | --- |
| `exit`、`duration` | Git 的退出码和耗时 |
| `stdout`、`stderr` | 两路输出各自的字节数。数字 0 表示该路没有内容 |
| `run-demo/run.json` | 这次运行的报告。原始输出保存在同目录的 `stdout`、`stderr` 中 |

只想重新看到版本信息，可以读取已保存的标准输出。

```sh
runx output run-demo --stream stdout --raw
```

如果要[比较两次运行](#比较两次运行)，请为每次运行使用不同目录。想查清为什么命中了不同的 Git，请先读[用离线报告解释差异](#用离线报告解释差异)，在运行前采集 PATH 和查找报告。

## 判断命令如何结束

执行时，子进程非零退出会让 Runx 返回 1。用 `--json` 查看 `result.exit_code` 和 `error.code`。在 Linux 上，143 可能来自[主动退出或信号终止](exitx.md#四个工具怎样记录退出状态)，两者都报 `nonzero_exit`。

如果 Runx 自己超时或处理了取消请求，`result.exit_code` 为 `null`。超时报 `timeout`、`result.timed_out=true`，返回 124。取消报 `cancelled`、`result.cancelled=true`，返回 1。

## 查看上次运行的报告

```sh
runx show run-demo
```

只读取已有记录，不会重新执行 Git。查看历史报告成功与原命令是否成功是两个不同结果。

Linux 读取记录时按实际路径进入目录。如果 `step` 是指向 `real/sub` 的目录链接，`runx show step/../run-demo` 读取的是 `real/run-demo`。`output` 和 `compare` 也遵循这个顺序。

若 `run.json` 中的字符编码损坏，`show`、`output` 和 `compare` 都会返回 3（`invalid_record`）。请从备份恢复整份记录目录。合法的替换字符 `U+FFFD` 不受影响，两路原始输出仍可保存任意二进制内容。

## 比较两次运行

再保存一次，使用另一个新目录。后面的比较命令只读目录中的文件。

```sh
runx --out run-next -- git --version
runx compare run-demo run-next
runx compare run-demo run-next --json
```

先看“一致”或“有差异”。命令、参数、退出状态、stdout 或 stderr 的原始内容不同会返回 1。即使字节数相同，也可能有差异。仅耗时变化返回 0。记录里的非零退出、超时或取消作为历史状态比较。比较本身失败会返回 2、3、4、5 或 10。脚本可以读取 `result.equal`，差异时仍有比较结果，工具错误时 `result` 为 null。

从 0.13.0 起，默认就能看到差异位置。假如两次构建输出的字节数一样，仍可能看到下面这样的结果。

```text
退出状态  0 → 7
stdout    65538 → 65538 字节，内容不同，首差字节偏移 65537（从 0 开始）
stderr    12 → 12 字节，内容不同，首差字节偏移 2（从 0 开始）
上下文    两次均未采集，无法核对目录、平台和程序路径（不影响结论）
```

这表示后一次命令返回 7，两路内容都变了。想看错误输出从哪里开始变化，可以在私有终端用 `runx output run-next --stream stderr --offset 2 --limit 16` 查看一小段。比较本身不显示命令、参数值或输出正文。若一边是另一边的完整前缀，首差偏移就是短流的字节数。

还想看行号时，加上 `--text-diff`。

```sh
runx compare run-demo run-next --text-diff --json
```

脚本分别读取 `result.stdout.byte_diff.first_changed_offset` 和 `result.stderr.byte_diff.first_changed_offset`。相同为 null，数字 0 表示第一个字节就不同。旧脚本可继续传 `--byte-diff`。`--text-diff` 只在每路前 65536 字节内找首个不同的行，行号从 1 开始。前缀相同或含 NUL、无效 UTF-8 时，仍可用字节偏移定位。

比较结果总有 `result.context`。看 `before_source` 和 `after_source` 判断两次是否采集过上下文。null 表示当时未采集，不能推出两次运行位置相同。只想知道输出有无变化时，到这里就够了。要解释程序选择变化，再按需加载[已有离线报告](#用离线报告解释差异)。比较不会自动重跑命令或补采环境。

## 核对参数边界

`result.command` 是方便阅读的摘要，不能直接当作 Shell 命令重跑。要核对程序名和每个参数，查看运行时或 `runx show` 的 JSON 中的 `result.argv`。它按顺序保留 `--` 后的各项。

在有外部 `printf` 程序的 Unix 系统上，选两个新目录。第一条只传一个值，第二条传两个值，各带一个双引号。

```sh
runx --json --out one -- printf '%s\n' 'a b'
runx --json --out two -- printf '%s\n' '"a' 'b"'
runx compare one two --json
```

两次摘要都以 `"a b"` 结尾，`printf` 却分别输出一行和两行。比较返回 1，`result.command_changed=false`、`result.argv_changed=true`、`result.equal=false`。即使输出碰巧相同，参数不同也会判为有差异。

下表只列出格式串之后的参数。左列用 JSON 表示，右列是解码后的摘要末尾。

| `argv` 末尾各项 | `command` 末尾 |
| --- | --- |
| `["a b"]` | `"a b"` |
| `["\"a","b\""]` | `"a b"` |
| `[" "]` | `" "`，引号内有一个空格 |
| `[""]` | `""`，保留一个空参数 |
| `["a\"b"]` | `a"b`，原有引号仍在 |
| `["a\nb"]` | `a` 和 `b` 之间有实际换行，仍是一个参数 |

## 核对命令的运行位置

使用新目录。`--context` 会把工作目录、平台和可用的可执行文件路径写入记录。路径可能包含用户名或项目名，分享前请检查。

```sh
runx --context --out run-here -- git --version
runx show run-here -v
runx compare run-demo run-here --json
```

`process_image` 表示启动后观察到的进程映像，脚本可能显示解释器。`explicit_path` 仅由命令中写明的路径推断。短进程已退出、访问受限或使用 `--dry-run` 时可能只能推断，无法判断则显示 `unavailable`。未启用时，执行记录与 `show` 不包含 `context` 字段。

比较只显示变化和路径依据，隐藏具体路径。上例第一份记录未采集上下文，因此变化项为 null。两份都采集时，目录、平台或同一依据的路径可逐项比较。仅上下文变化仍返回 0。时长为负、字段重复或状态冲突的历史记录会报 `invalid_record` 并返回 3。

## 用离线报告解释差异

如果没有旧基线，先用 [driftx verify](driftx.md#不生成快照直接核对项目要求) 检查项目当前的要求。无法事后恢复的旧程序路径或旧环境请保留为未知。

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

例如目录甲和乙中都有同名程序，第二次将乙排在甲之前。`path_reordered` 为 true 且没有目录增减时，说明顺序变了。再看 `selected_changed` 判断首选是否改变。最后单独看退出码和两路输出，两个版本也可能产生相同结果。只检查 PATH 时，`tool_changes` 和 `env_changes` 为 null。

不要把 `before-path.json` 直接交给 `whichx --env`。快照保存目录数组，Whichx 需要 [PATH 原始字符串](whichx.md#排查相对搜索目录)。要保留当时的首选路径，应当时就运行 `whichx --json` 并保存查找报告。

Runx 不会自行采集或重跑命令，环境和查找结果不影响执行记录比较的退出码。每份报告最多 1 MiB，须为单份 UTF-8 JSON 对象。查找报告须成对提供，查询名必须与对应记录的第一个参数完全一致。单独使用 Driftx 报告无需提供查找报告。报告无效返回 3，找不到返回 4。诊断只显示变化和数量，原始报告仍可能含路径和环境变量原值，请妥善保管。

## 保存前遇到同名文件

从 `0.12.0` 起，`--out` 目录里已有 `stdout`、`stderr`、`run.json` 或 `.runx-incomplete` 中的任一项，命令就不会启动。空文件、目录、硬链接和指向不存在目标的符号链接也算冲突。此时返回 3（`invalid_out`），保留原件。目录里只有其他名称的文件仍可保存。

原先反复写入同一目录的脚本，请给每次运行分配新目录，把该路径传给后续的 `show`、`output` 或 `compare`。可以先用 `--dry-run` 检查已有目录，预演不占用目录，实际执行时还会重新检查。

## 目录未完成写入时

保存失败时，先看错误消息。提示“命令未启动”表示本次没有执行子命令。提示“命令已启动”时，捕获、校验或发布记录可能失败，命令却已经产生了外部影响。即使 JSON 中 `result` 为空，也不要自动重跑。如果启动阶段本身报错，请先核实进程和现场。

在 Linux 挂载盘上保存记录需要目录锁、独占创建和同目录硬链接。可先用无副作用的 `runx --out check-record -- /usr/bin/true` 检查新目录，再用 `runx show check-record` 确认能读回。挂载盘不支持这些操作时，后续记录请改存到支持它们的本地文件系统。

嵌套目录可以用 `--out logs/today/run-demo` 一次创建。若写作 `--out step/../run-demo`，`step` 必须是已存在的普通目录。遇到链接、文件或缺失项时，程序在执行命令前返回 3。
请在可信本地目录中保存记录。占用中的目录会拒绝另一次写入。若发现 `.runx-incomplete`，可能仍在写入，也可能上次执行中断。不要手动删除标记或据旧报告判断新结果。先检查进程、两路文件和实际副作用。保留原目录以便排查。确认需要再次执行后，请改用新目录。

新记录在读取前会校验两路完整内容，即使只请求一小段。旧版 v1 缺少摘要，只能验证长度，`runx compare run-demo run-next -v` 可查看版本。摘要无法证明记录的来源。

比较 v2 记录时，Runx 在校验过程中定位差异。即使第一个字节已经不同，也会检查尾部和另一条流。校验失败时没有可用的偏移或行号。

## 使用提示

先用 `--dry-run --json` 核对 `result.argv`。即使没有启动子命令，`--env --json` 也会在这次的标准输出中包含环境变量原值。`-v --env` 的人类输出只给出变量数量。`run.json` 和 `show` 不包含这份环境快照。分享前也要检查命令参数和保存的两路输出。

如果 `--out` 提示最终记录超过 1 MiB，命令已经执行。先核对输出和实际副作用，再决定是否重试。

不要把真实密码写进参数。要判断命令实际运行了哪个文件，需要单独的执行证据，不能只看记录里的命令名。

## 用文件传入参数

将参数写入 `args.rsp`，在命令行用 `@args.rsp` 读取。嵌套的文件名也从当前工作目录查找。Unix 先进入链接指向的目录再处理 `..`。命令行的 `--` 之后全部传递给子命令，不展开其中的 `@`。响应文件解析失败不会创建记录或启动子命令。

一次命令的响应文件合计最多 8 MiB、65,536 个分词、4,096 次引用。重复引用也计入，超限返回 2。遇到限制时可去掉重复引用、缩短清单或分批运行。
