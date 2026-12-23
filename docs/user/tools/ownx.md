# ownx · 查出谁在监听端口

假设你已经在本机启动了一个监听 TCP 8080 的服务。把端口换成自己遇到冲突的端口。

```sh
ownx 8080
```

第一列是进程号，第二列是进程名。例如 `1234  python` 表示 PID 1234 的 Python 在监听。查询不会停止服务。Linux 下如果端口表里没有对应记录，Ownx 不再逐个查找进程的文件描述符。

Linux 进程名末尾也可能带回车或换行。文本表将它们显示为 `\x0d` 和 `\x0a`，制表符显示为 `\x09`，反斜杠显示为 `\\`。脚本要取原名时，请使用下方 JSON 中的 `name`。

## 将查询结果交给脚本

```sh
ownx --json port 8080
```

结合退出码和错误字段区分查到监听者、未找到监听和读取受限。

## 怎样判断未见结果是否可靠

```sh
ownx --diagnostics --json port 8080
```

观察顶层的 `diagnostics`。例如查询 TCP 监听的 `scope` 为 `tcp_listeners`。

| observation | 含义 |
|---|---|
| `observed` | 已见匹配项。`limited: true` 表示结果可能不全，已确认的持有者仍有效。 |
| `not_observed` | 本次可见范围内没有匹配项。 |
| `unknown` | 无法确认。请结合 `reason`、`error.code` 和退出码判断。 |

`reason` 中的 `permission_denied` 表示访问被拒，`partial_read` 表示读取不全，`module_timeout` 表示单个进程的模块枚举超时，`owner_unknown` 表示看到资源却无法确认全部持有者。未检测到限制时为 `visible_scope`，仍可能有系统隐藏的进程。非法输入等查询错误保留原错误码。Linux 的命名空间、Windows 文件占用接口的覆盖范围和快照时点都会影响结果。

`--diagnostics` 仅解释当前查询已有的信息，不提升权限、不连接端口。命中仍返回 0，端口未命中仍返回 1，关键数据无权读取时仍返回 5。省略 `--json` 时说明写到标准错误，`-q` 隐藏额外说明。原有错误和显式请求的 JSON 诊断仍保留。

## 查看占用依据

```sh
ownx --explain port 8080
ownx --json --explain port 8080
```

`--explain` 包含可见性诊断。文本说明写到标准错误，脚本可读 `diagnostics.evidence`。例如，同一进程在两个地址上监听时，`matches` 可能是 2，`confirmed_pids` 只有一个进程号。若 `unresolved` 为 1，说明另有一条可见记录无法归属，不能把占位 PID 0 当成持有者。所有记录都无法归属时，退出码仍为 5，`result` 为 null，证据中仍可见记录数。关键数据不可读时数量为 null。

`source` 标明系统接口，`explanation` 和 `limitation` 分别解释判断依据和局限。例如，Linux 端口查询会把套接字 inode 与进程的文件描述符匹配，可能受命名空间限制。Windows 文件查询仅覆盖 Restart Manager 列出的进程，不能据此断言文件被独占。对其他查询也可使用此选项，不会连接端口或释放资源。

## 在当前会话加载静态补全

加载补全会在当前 Shell 执行脚本。确认本机 ownx 来源可信后，可用下面的快捷方式。需要先检查内容时，跳到后面的分步用法。

```bash
source <(ownx --completion bash)
```

```zsh
autoload -Uz compinit
compinit -D
source <(ownx --completion zsh)
```

```powershell
$xutilsCompletion = ownx --completion pwsh
if ($LASTEXITCODE -eq 0) { . ([scriptblock]::Create($xutilsCompletion -join "`n")) }
```

**先检查再加载同一份脚本。** 在 Bash 中生成并查看临时文件。Zsh 中把 `bash` 改成 `zsh`，加载前先按上例初始化 `compinit`。

```bash
completion_file=$(mktemp) && ownx --completion bash > "$completion_file" && cat "$completion_file"
```

只有生成成功且内容符合预期时，才在同一窗口运行 `source "$completion_file"`。用完后可删除该临时文件。PowerShell 可先单独执行上例第一行，确认 `$LASTEXITCODE` 为 0 后输入 `$xutilsCompletion` 查看内容，确认后再执行第二行。

生成脚本时只能单独使用 `--completion`。加载后输入 `ownx soc` 并按 Tab，可补成 `ownx socket`。脚本只提供子命令、选项和 Shell 名，不读取进程或服务，不安装到配置文件。`--` 后停止提供 ownx 候选。

## 使用提示

要查 UDP 端口，请用 `ownx udp 8080`，把 8080 换成要查的端口。

端口监听与客户端能否连通是两个问题。查询本机归属用 ownx，检查连通性用 [portcheck](portcheck.md)。跨用户观察可能受限。Linux 上查询文件时，留意读取受限的提示。已有结果能证明看到了哪些持有者，空结果不能排除不可见的进程。

[完整参数、结果与退出码](../../tools/ownx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
