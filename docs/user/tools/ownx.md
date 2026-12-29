# 用 ownx 查出谁在监听端口

服务启动时报端口已被占用，可以直接查本机 TCP 监听者。把 8080 换成报错里的端口号。

```sh
ownx 8080
```

第一列是进程号，第二列是进程名。同一个进程在多个地址监听时可能出现多次。第一列显示“未确认”表示看到了监听记录，但无法确认持有者。查询不会停止服务。加 `-v` 查看每行的绑定地址，要按地址核对进程可用 `--explain`。

- 找到了进程，想知道谁启动了它？把进程号交给 [proctree](proctree.md)，例如 `proctree --pid 1234 --ancestors`。
- 没有看到结果？先看诊断，区分[未发现监听和信息不足](#怎样判断未见结果是否可靠)。
- 只想试一下客户端能否连接？用 [portcheck](portcheck.md)。

Linux 进程名中可能有控制字符。文本表把回车、换行、制表符和反斜杠分别显示为 `\x0d`、`\x0a`、`\x09` 和 `\\`。脚本需要原名时请读取 JSON 的 `name`。

## 将查询结果交给脚本

只需要 TCP 监听者的进程号时，使用静默模式。

```sh
ownx -q 8080
```

每行一个已确认的正 PID，按首次出现的顺序去重。未确认的记录会跳过。如果还要知道哪些地址无法归属，请读取 JSON。

```sh
ownx --json port 8080
```

查询成功时，`result.listeners` 保留每条监听记录。`listener_count` 是记录数，可能大于进程数。从 0.13.0 起，未确认的 `pid` 由 0 改为 `null`，脚本应跳过空值。全部无法归属时返回 5，未见监听时返回 1。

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

先核对报错里的地址和端口。例如下面两个进程都在监听 8080，一个绑定 IPv4 回环地址，另一个绑定 IPv6 回环地址。不能仅凭端口号判定哪个进程导致绑定失败。

```text
ownx: TCP 127.0.0.1:8080  已确认 PID 1250，未归属 0 条
ownx: TCP [::1]:8080  已确认 PID 2180，未归属 0 条
```

同一个地址也可能列出多个进程号。看到 `0.0.0.0` 或 `[::]` 时，还需考虑通配绑定和服务的双栈设置。请检查启动日志中的系统错误，监听记录无法单独说明连通性、独占关系或启动失败原因。

`--explain` 包含可见性诊断。文本说明写到标准错误，脚本可读 `diagnostics.evidence`。从 0.14.0 起，TCP 端口的 `bindings` 按地址族、地址和端口分组，每组各列 `confirmed_pids` 和 `unresolved`。汇总的 `matches` 按可见记录计数，同一 PID 在多个地址出现时，汇总的 `confirmed_pids` 只列一次。

全部无法归属时，退出码为 5，`result` 为 null，但仍能从 `bindings` 看见监听地址。未见监听时数组为空。关键数据不可读时没有这个字段，数量为 null。两种情况都要结合 `limited` 和 `reason` 判断。

`source` 标明系统接口，`explanation` 和 `limitation` 分别解释判断依据和局限。例如，Linux 端口查询会把套接字 inode 与进程的文件描述符匹配，可能受命名空间限制。Windows 文件查询仅覆盖 Restart Manager 列出的进程，不能据此断言文件被独占。对其他查询也可使用此选项，不会连接端口或释放资源。

## 文件改写或删除失败时查什么

把路径和进程号换成实际值。先查关联进程，再按需要核对该进程打开的文件和文件映射。

```sh
ownx --explain file report.csv
ownx files 1234
ownx maps 1234
```

| 看到的证据 | 能说明什么 |
|---|---|
| `file` 列出两个进程 | 两者都与文件有关。Linux 按可见文件描述符匹配，Windows 按 Restart Manager 返回的关联进程判断。两个程序可以同时只读打开文件。 |
| `files` 列出该路径 | 当前观察到打开的文件，无法据此确定是否持锁或是否允许共享写入。 |
| 只有 `maps` 列出该路径 | 仍有映射。原来的文件句柄可能已关闭，不能据此断定进程仍在写文件。 |

要确定改写或删除失败的原因，请回到原操作的系统错误，区分共享冲突、权限不足或路径问题。ownx 不尝试写入、删除文件或解除锁定。未列出持有者时，仍应核对可见范围。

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
