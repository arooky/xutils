# watchfile — 监视本地文件/目录变化

> 状态：v0.9.2 定稿 · 技术栈：C++（CMake + vcpkg，C++ 线第五个工具）· 版本目标：0.9.2 · 日期：2026-12-31

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

<details>
<summary>早期方案和版本沿革</summary>

> 早期设计。v0.5 已发布 `--hash`。v0.6 只做 **`--diff`**：对普通文本文件记住上一拍 UTF-8 正文，本拍输出有限 unified diff（`result.diff`，与人类轨同源一块）。输出硬上限 **4096 字节**，超出截断并设 `truncated=true`。二进制 / 无法当 UTF-8 解码 → **无 `diff` 字段**（不塞 hex）。目录事件、新建无旧内容、删除无新内容：**省略** `diff` / `truncated`（不写空对象、不写 null）。缺省不加 `--diff`，与 v0.5 兼容。可与 `--hash` / `--once` / `--timeout` 组合。不做完整 `.gitignore`、轮询降级、macOS FSEvents、git diff 全家桶、把整文件正文无上限打到 stdout。不改 encx / diffline / hashx。v0.6.1 不新增 flag、不升 minor、不改依赖：`--debounce` / `--timeout` 在 `std::stoull` 成功后若无法安全落入 `std::chrono::milliseconds::rep`（含 `ms` / `s` / `m` 换算），收成 `invalid_input` / 退出码 3。`0` / `0ms` / `0s` / `0m` 仍合法。v0.6.2 仍不新增 flag、不升 minor、不改依赖：Windows 按 CommandLineToArgvW 规则转义引号前与结束引号前的反斜杠，子进程 argv 与传入字节一致；Linux 用 CLOEXEC 管道上的 exec errno 区分启动失败与真实退出码，`waitpid` 遇 `EINTR` 重试，只在拿到该子进程状态后解码。成功启动后自行退出 126/127 仍保留 `then_exit_code`。保留 v0.6.1 的 duration 上限。不改 Ctrl+C 策略、timeout 范围、事件流，也不改 Windows 上成功 `CreateProcessW` 之后的退出码解释。v0.7.0 只新增可重复 **`--ext`**：按 basename 最后后缀做大小写敏感白名单，只过滤事件。`txt` 与 `.txt` 等价并精确去重。在 `--exclude` 之后、`--hash` / `--diff` / debounce 之前丢弃未命中事件；被滤事件不计 `count`、不触发 `--then` / `--once`、不延长防抖。`renamed` 任一侧命中即保留，但 `--exclude` 任一侧命中仍先排除。`overflow` / `watch_gone` 与 `--initial` 不受过滤。不新增 JSON 字段。不按后缀裁剪内核目录注册和目录 rename 维护；`--diff` 启动预读不变，`--ext` 不是读取隔离。不做完整 `.gitignore`、SkipDir、轮询降级、macOS FSEvents。v0.7.1 不新增 flag、不升 minor、不改依赖：`--ext` 与 `--exclude` 用 CLI11 `type_size(1)`、`allow_extra_args(false)` 与 `TakeAll`，每次恰好一个值且可重复；位置路径不再被向量选项吞掉。后缀白名单与 glob 语义不变。smoke 的 `--initial --then` 空闲命令在 Windows 用 `cmd.exe /c exit 0`，在 POSIX 用 `sh -c "exit 0"`，仍断言退出码 124。

</details>

## v0.9.2 每批事件摘要占一行

用 `watchfile demo` 观察目录时，默认显示时间、事件类型和路径，配对的改名事件同时显示旧名和新名。Linux 后端从 `inotify_event.name` 取文件名，按 NUL 识别结束，名称内的换行和制表仍属路径。直接拼接会让一个事件占多行，ESC 还可能改变终端显示。普通摘要、差异标题和工具自身的诊断将反斜杠、换行、回车和制表显示为 `\\`、`\n`、`\r`、`\t`。其他 C0、DEL 和无效 UTF-8 字节显示为 `\xHH`，C1、行段分隔符和双向控制符显示为 `\uHHHH`，保留普通中文。颜色只用于事件类型。

`--diff` 的人读标题在 4096 字节上限内转义路径，Windows 标题先将分隔符转为 `/`。不转义差异正文或子进程输出。`-q` 保留路径原文和末尾换行，路径本身可能跨行。脚本要区分路径边界时读取 `--json` 的 `path` 和 `old_path`。JSON 差异标题、过滤、防抖、命令参数及编码失败处理沿用原规则。

## v0.9.1 执行命令前检查 JSON 路径

任务是收到一次变化后执行命令，并让脚本从同一条 JSON 读取文件名和执行状态。`watchfile demo` 默认只显示事件。加 `--json --once --then -- 命令` 后，事件要能标识原文件。按 Linux 后端源码和 `then_acceptance.py` 的真实目录用例，inotify 可以报告含单字节 `FF` 的文件名，严格 JSON 序列化无法将这类字节写成 UTF-8。若用替代字符修补，结果可能指向另一个确实带有 `U+FFFD` 的文件。

`--json` 在打开监视和 `--initial` 前检查监视路径。过滤与防抖后，先刷新已有的溢出警告，再检查本批将写出的 `path` 及非空 `old_path`，通过后才生成差异标题、执行 `--then`。路径无效时输出一行 `ok=false`、`result=null`、`error.code=invalid_input` 的 JSON，退出 3，不执行本批命令。已经执行的初始命令和早先批次不受影响。检查只针对报告保留的路径，逐条判断可用 `--debounce 0`。合法换行按 JSON 转义，合法的 `U+FFFD` 原样保留。普通摘要与 `-q` 的显示差异见上节。

序列化先生成完整字符串再写出。其他字段若触发 JSON 编码异常，返回 `serialization_failed` 和退出码 1。错误诊断自身含非法字节时保留原错误码并省略原文。编码检查不能预防管道中途关闭，也无法撤销已经启动的命令。

## v0.9.0 合并后仍能判断本批是否收到溢出通知

任务是在连续保存后判断能否只处理显示的路径。`watchfile demo` 默认按批显示时间、事件类型和末条路径。对照下节引用的系统接口，Linux 后端接收 `IN_Q_OVERFLOW`，Windows 后端也会遇到无法取得变化明细的情况。按后端源码，两者都用 `overflow` 表示事件可能遗漏。Linux 递归补充监视失败也可生成该通知。仅保留最后的路径或只看 `kind` 都会漏掉混合批次中的风险。

批内对所有事件的溢出状态取逻辑或，随批次取出并重置。只要本批收到过溢出通知，就向 stderr 写一次“监视事件可能遗漏，请重新扫描目录”，包括 `-q` 和 `--json`。先刷新警告再调用 `--then`，刷新失败时返回 1，不启动命令。溢出本身不改变退出码，不额外触发命令，也不自动重扫。逐条模式无法恢复后端已经遗漏的事件。

所有事件对象都带布尔字段 `result.overflowed`，包括带 `then_failed` 的事件。旧版没有此字段，读取跨版本记录时不能把旧版 `mixed` 当作确认未溢出。固定序列测试注入溢出、创建和修改事件，检验溢出位于首、中、尾或重复出现，以及无溢出和下一批重置。测试控制事件源，不依赖真实系统队列耗尽。

## v0.8.7 连续变化和递归正文缓存

以连续保存文件为例，[inotifywait](https://man7.org/linux/man-pages/man1/inotifywait.1.html) 的 `inotifywait demo` 默认等一次变化，向 stdout 写目标、事件名和文件名，诊断走 stderr。加 `-mr` 可持续监视子树，注册大量子目录会受系统配额限制。[inotify](https://man7.org/linux/man-pages/man7/inotify.7.html) 可能合并尚未读取的相同事件，[ReadDirectoryChangesW](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-readdirectorychangesw) 缓冲区溢出时可能丢失整批详细记录。watchfile 保留尾部防抖和溢出事件。`count` 只统计过滤后实际接收的逻辑事件，不能据此还原磁盘写入次数。

防抖期间只保留一个待输出批次。每次接收通过过滤的事件时仍立即读取需要的哈希和正文，更新上一份快照。只有最后一条事件可能输出差异，因此出批时才用它在观察时已采集的两份正文生成 unified 文本。防抖结束和命令执行后都不再为这次比较读文件。持续写入不会强制定期出批，停止与超时沿用下节规则。

仅对目录的 `--recursive --diff` 限制快照缓存。Windows x64 普通 Release 对照中，2,048 个各 32 KiB 的文本文件合计 64 MiB，旧版三次启动后改一个文件，工作集峰值约 74 MiB。取该正文规模的一半作为常驻快照的 **32 MiB** 逻辑预算。每项按 UTF-8 相对路径字节数、原正文的字节数与 128 字节固定开销计费。固定项估算 64 位有序映射节点、字符串和共享所有权的开销，使空文件也消耗预算。即使忽略路径也至多容纳 262,144 项。预算不限制整个进程，分配器开销、临时读取、防抖末条所引用的旧正文、差异计算、哈希记录、后端队列和轮询元数据另计。每份正文仍限 256 KiB。

启动时按路径键的字节序保留能放下的最长前缀，扫描顺序不影响同一组键及正文的选择。事件到来后优先保留本次读到的正文，必要时从缓存中字节序最大的其他键开始回收。删除、读不到正文、重命名和覆盖均先退回对应旧项额度。重命名只取旧名快照作比较依据。后续可读事件重新建立快照，即使缓存已满也能继续跟踪最近修改的文件。

当缓存曾受限，批尾修改或重命名读到了新正文却没有旧快照，JSON 会带 `diff_cache_limited: true`，人类轨提示缺旧快照，仍省略 `diff` 和 `truncated`。这只说明本轮曾受限，无法断言该文件缺失的具体原因。重新配对后标记消失，空差异仅在实际比较后才可能出现。新建、删除、非文本、读取失败和未启用递归差异时不加该标记。`-q` 人类轨仍只打印路径。

验收用固定序列逐批比对总数、类型、路径、重命名两端、哈希和正文对，覆盖无静默窗口、跨路径交错、删除再创建和零防抖。另在真实目录核对缓存边界、回收、观察时点与双轨输出，并保留停止、过滤、子进程及超时验收。

## v0.8.6 停止与命令输出

Ctrl+C、Windows Ctrl+Break 或 Linux SIGTERM 请求停止时，已进入防抖队列的变化仍按原规则合并输出。监视器发现停止请求后不会启动新的 `--then`，此时 `then_exit_code` 为 `null`。启动前和准备好参数后都会检查停止标志，覆盖 `--initial` 及普通事件。已经进入系统启动调用的命令仍等待真实结果，watchfile 不另行杀死它。终端给整个进程组发出的信号仍可能直接影响命令。输出失败仍按原策略处理。`--once --timeout` 到期时，已有事件的命令照常执行，没有事件返回 124。

默认子命令继承标准流，直接运行会向调用者的标准输出写普通文本。为使 `--json` 的每行始终可以独立解析，只有该模式将所有 `--then` 命令的标准输出转到标准错误，包括初始执行。Linux 在子进程内用 `dup2(2, 1)`，调用方关闭 stderr 时把普通输出转到 `/dev/null`，避免传出内部句柄。Windows 用 `STARTF_USESTDHANDLES` 和显式句柄列表传入标准输入及诊断流的副本，不改父进程的标准流。命令输出不经 watchfile 缓存和重编码。调用方应分别消费两个流，并避免用 `2>&1` 合并。

可复核的对照见 `xutils-cpp/tests/watchfile/then_acceptance.py`。同一子命令在文本模式把 `child-out` 和 `child-err` 分别写到两个流，在 JSON 模式两者都应出现在 stderr。测试使用真实进程组、监视提交与入队观察点，分别覆盖原生和轮询停止、输出故障、在途命令的非零码、超时冲刷与无事件超时。

## v0.8.5 长时限

`--timeout` 和 `--poll` 接受的毫秒上限保持不变。用单调时钟记录经过的时间，先换算已经过去的整毫秒，再从原时长扣除。即使传入 `9223372036854775807ms`，也不会直接把整个时长换成纳秒加到时钟上。轮询不会因等待分段提前扫描。总时限到达时，已有待输出事件仍先输出，没有事件才返回 124。

[Linux poll(2)](https://man7.org/linux/man-pages/man2/poll.2.html) 用负值表示无限等待，[Windows WaitForMultipleObjects](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-waitformultipleobjects) 为此保留 `INFINITE`。两平台每次最多等待 `INT_MAX` 毫秒，醒来后按实际经过时间重算。这样 `2147483648ms` 和 `4294967295ms` 也有明确上限。等待期间仍可响应停止请求。

## v0.8.4 日常用法

把单次监听放在可执行命令之前，先说明另开终端触发事件、等待上限和命令副作用。根帮助先列准备步骤和示例，再列完整选项。人类轨对未知选项指出具体参数，JSON 保留原有解析消息。沿用原有选项、数据布局、JSON 字段及退出码。

## 1. 一句话定位

### v0.8.3 参数解析与终端恢复

缺少路径或选项写错时，参数解析器可能先报告 `path is required`。人类模式保留原错误，在 stderr 追加中文提示，请核对监视路径和选项，并用 `watchfile --help` 查看用法。stdout 保持为空，退出 2。传入 `--json` 时仍只向 stdout 写原 `usage_error` 对象，不把提示拼进原始消息。版本号随本补丁更新。

Windows 只为接入控制台的输入或输出切换 UTF-8，在正常返回前刷新标准流并尝试恢复原代码页。控制台由多个进程共享，若代码页已被改为其他值则保留外部修改。强制终止时不能保证恢复。监视和执行子命令的行为不变。

### v0.8.2 兼容修复与验收范围

0.8.2 保留 0.8.1 的命令面、监视/过滤/防抖顺序和 JSON 字段。原成功路径遇到标准输出或诊断流写入/刷新失败改为退出 **1**；已有业务非零码（含超时 **124**）优先保留。事件输出首次失败即停止监视，不继续处理事件或执行后续 `--then`，不向已经失败的 stdout 追加错误 envelope。Linux 原生 SIGPIPE 按系统信号语义保留，不伪造普通退出 1。`then_failed` 的同一事件仍使用原 envelope；该命令失败与输出失败同时出现仍为 1。

根帮助增加两个日常有界成功任务：准备临时目录后接收真实文件变化；扩展名过滤噪声后执行显式 shell 的受控标记命令。每条说明触发、8 秒期限、预期与清理，保留旧超时/错误示例为负例。Windows PowerShell 与 Linux POSIX shell 分别给出原生命令，不把引号语义混用。

可靠性诊断保留首次截断 diff 失败原件和真实父等待/子退出/强停状态；补足写入 API、实际监视提交与启动 diff seed 观察。最多 30 次定点和 3 次完整 Debug 试验，出现失败即保存归因，不延长期限、自动重试或删断言。测试内部观察器不增加公开 CLI；固定睡眠、`-vv`、`--initial --then` 均不是就绪证据。未复现时明确最初根因未知。hash 与非递归夹具按完整发布/仅修改已存在子文件稳定化，不能宣称与旧偶发同根因。

必需验收为 Windows/Linux 原生普通 Debug、普通 Release 完整 CTest，Linux ASan+UBSan 完整 CTest 与真实正负控制；普通 Release 执行原 Hashx 资源预算和七工具 strict smoke。本产品另核两帮助任务、真实输出故障、取消、过滤、then、diff、hash，记录 SHA、双流、退出码、原件 hash。所有正常输出、无事件 124、既有非零业务与负例保留。

watchfile 监视一个**已存在**的本地文件或目录的变化，可在防抖后执行命令；**默认非递归**，目录目标加 `--recursive` 则监视子树，可用 `--exclude` 丢掉匹配 glob 的事件，可用可重复 `--ext` 只保留 basename 最后后缀命中的事件。缺省不在启动时跑 `--then`；`--initial` 才在进循环前跑一次。可选 `--hash` 对普通文件附带 SHA-256 并丢掉内容未变的事件。可选 `--diff` 对普通文本附带有限 unified diff。不做跨机器、不做 nodemon 生态（完整忽略规则 / 热重载）。

核心边界（防止功能膨胀）：

- 只做「盯一个路径 + 尾部防抖 + 可选跑 argv」；v0.2 增加可选子树监视；v0.3 增加可重复 `--exclude` glob；v0.4 增加 opt-in `--initial`；v0.5 增加 opt-in `--hash`；v0.6 增加 opt-in `--diff`；v0.7 增加可重复 `--ext` 后缀白名单（只过滤事件）；v0.8 增加显式 opt-in `--poll`。不做完整 `.gitignore`、不按后缀 SkipDir、不跨主机、不在原生事件不可用时自动改走轮询、不做 git diff 全家桶 / 无上限正文（§6）。
- 文件目标：监视**父目录**并按 basename 过滤（覆盖编辑器「写临时文件再 rename」）；目录目标默认只看该目录的**直接子项**；`--recursive` 时看相对监视根的整棵子树。
- Windows 与 Linux 分文件实现内核等待；`--poll` 是双方共用的第三份后端（`watch_poll.cpp`），产出同一种 `RawEvent`。输出层才把事件归一成 `created` / `modified` / `deleted` / `renamed` / `overflow` / `mixed`。轮询不产出 `renamed` / `overflow`。
- 缺省启动时**不**先跑一遍 `--then`（拒绝 nodemon 默认）；`--initial` 才在打开监视之后、进入 wait 循环之前用同一 argv 跑一次。

## 2. 命令面

```
watchfile [options] <path>
watchfile [options] <path> --hash
watchfile [options] <path> --diff
watchfile [options] <path> --ext txt
watchfile [options] <path> --ext .txt --ext md
watchfile [options] <path> --poll 100ms
watchfile [options] <path> --then -- <command> [args...]
watchfile [options] <path> --initial --then -- <command> [args...]
```

入口形态论证（conventions §1.1）：watchfile 只有一个核心动作——「监视路径」。`path` 是名词，选项是修饰（`--debounce`、`--once`、`--recursive`、`--exclude`、`--ext`、`--initial`、`--hash`、`--diff`、`--poll`、`--json`）。`--then` 不是另一套动词工作流，而是监视成功后的副作用，故采用**平坦式**。外部命令一律用 `--` 分隔（conventions §1.1），**不走 shell**。

对标：`fswatch`、`entr`、`watchexec`、`inotifywait`、nodemon、chokidar。xutils 侧要可脚本化的单路径监视，不要完整开发服务器生态。

JSON envelope 的 `command` 字段恒为工具名 `watchfile`（对齐 sizex / timex / headx / proctree 平坦式惯例）。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 平坦式；单路径；非递归；debounce；`--once` + `--timeout`；`--then -- argv`；`--dry-run`；双轨；Win32 `ReadDirectoryChangesW` + Linux `inotify` | 最小可用集 |
| v0.1.1（已发布） | `--then` 非零：`--once` 退出 1，JSONL 该行 `ok=false`、`error.code=then_failed`，保留 `result.then_exit_code`；长跑不因此退出 | 不扩命令面；对齐已有标签 `watchfile-v0.1.1` |
| v0.2（已发布） | `--recursive`：目录目标监视子树；Windows `bWatchSubtree`；Linux 对已有/新建子目录补 `inotify_add_watch` | 默认仍非递归；标签 `watchfile-v0.2.0` |
| v0.3（已发布） | 可重复 `--exclude <glob>`：命中则丢弃，不进入 debounce / `--then` | 缺省无排除，与 v0.2 兼容；标签 `watchfile-v0.3.0` |
| v0.4（已发布） | `--initial`：打开监视后、进入循环前立刻跑一次 `--then`（同 argv） | 缺省不加则与 v0.3 兼容；无 `--then` 时传 `--initial` → **2**；标签 `watchfile-v0.4.0` |
| v0.5（已发布） | `--hash`：普通文件 SHA-256 hex 附带；同路径哈希未变则丢弃 | 算法写死；缺省不加则与 v0.4 兼容；标签 `watchfile-v0.5.0` |
| v0.6（已发布） | `--diff`：普通文本有限 unified diff 附带（4096 字节上限） | opt-in；缺省不加则与 v0.5 兼容（除 envelope `version`）；不是 git diff 全家桶；标签 `watchfile-v0.6.0` |
| v0.6.1（已发布） | 无新 flag。`--debounce` / `--timeout` 超出 `milliseconds` 可表示范围（含 `ms` / `s` / `m` 换算）视为非法时长（`invalid_input` / 退出码 3）；`0` / `0ms` / `0s` / `0m` 仍合法 | 不扩命令面、不升 minor、不改依赖；标签 `watchfile-v0.6.1` |
| v0.6.2（已发布） | 无新 flag。Windows `--then` argv 按 CommandLineToArgvW 转义反斜杠；Linux 以 exec 失败通知区分启动失败与真实退出码，`EINTR` 只重试等待。成功启动后的 126/127 保留 `then_exit_code` | 不扩命令面、不升 minor、不改依赖；envelope 与 `-V` 为 `0.6.2`；保留 v0.6.1 duration 行为；不覆盖 `watchfile-v0.6.1` |
| v0.7.0（已发布） | 可重复 `--ext <suffix>`：basename 最后后缀白名单，只过滤事件 | 缺省不加则与 v0.6.2 兼容（除 envelope `version`）；`txt` 与 `.txt` 精确去重；不做完整 `.gitignore` / SkipDir / 轮询 / macOS；标签 `watchfile-v0.7.0` |
| v0.7.1（已发布） | 无新 flag。每次 `--ext` / `--exclude` 恰好一个值，重复仍追加；位置路径不再被吞掉。smoke 的 `--initial --then` 空闲命令按平台选择 | 不改后缀与 glob 语义；envelope 与 `-V` 为 `0.7.1`；标签 `watchfile-v0.7.1`；不覆盖 `watchfile-v0.7.0` |
| v0.8.0（已发布） | 显式 opt-in `--poll <interval>`：`std::filesystem` 快照对比后端，下限 50ms。`backend=poll`。重命名表现为 `deleted` + `created`。事件路径分隔符固定 `/` | 不传 `--poll` 时原生后端与 JSON 字段集合与 v0.7.1 相同（除 envelope `version`）；不自动降级；不做完整 `.gitignore` / macOS FSEvents；标签 `watchfile-v0.8.0`；不覆盖 `watchfile-v0.7.1` |
| v0.8.1（已发布） | Windows diff/hash 读取允许 READ/WRITE/DELETE 共享，避免 rename 通知到达时仍存续的 DELETE 句柄导致误拒读 | 不新增 flag；真实拒读仍省略 diff、hash 为 null；Linux 读取和 native/poll 语义不变；标签 `watchfile-v0.8.1`，不覆盖 `watchfile-v0.8.0` |
| **v0.8.2** | 标准流首错停止、成功写错退出 1；根帮助两个真实有界任务；可靠性诊断与已知夹具修正 | 不新增 flag/JSON 字段；原业务非零和 Linux SIGPIPE 保留；原截断偶发仍未知；标签 `watchfile-v0.8.2` |
| **v0.8.3** | 参数解析错误增加中文恢复提示，Windows 正常返回时尝试恢复控制台代码页 | 保留原错误、JSON 字段和退出码，标签 `watchfile-v0.8.3` |
| v0.9+（扩展，仅记录不实现） | 完整 `.gitignore`、macOS FSEvents | 见 §10 |

v0.6 兼容说明：不传 `--diff` 时，监视范围、防抖、`--exclude`、`--initial`、`--then`、`--hash`、人类轨与 JSON `result` 字段与 v0.5 相同（envelope `version` 升为 `0.6.0`；`result` **不出现** `diff` / `truncated`）。后续扩展**不得**把 watchfile 做成 nodemon。

v0.6.1 兼容：命令面与 JSON 形状与 v0.6.0 一致（除 envelope `version` 升为 `0.6.1`）。合法时长行为不变，含 `0` / `0ms` / `0s` / `0m`。原先 `stoull` 成功但无法装入 `milliseconds` 的输入（无符号转有符号回绕，或 `s` / `m` 乘法溢出）现在退出码 **3**（`invalid_input`），不再构造回绕后的时长。不新增 flag。保留 v0.6 测试。

v0.6.2 兼容：命令面与 JSON 形状与 v0.6.1 一致（除 envelope `version` 升为 `0.6.2`）。duration 上限与 `0` / `0ms` / `0s` / `0m` 不变。Windows 仍直接 `CreateProcessW`，不套 `cmd.exe`；只修正带引号参数里反斜杠的转义，成功启动后的退出码解释不变。Linux 按 execvp 语义搜索 PATH（含 ENOEXEC 回退 /bin/sh），不额外套 shell。Ctrl+C 仍只置停止标志并 `request_stop`，不杀 `--then` 子进程。timeout 取值范围与事件字段不变。行为差只在原先会损坏的 Windows argv，以及 Linux 把「已启动且退出 126/127」误报成 `command_not_found`。不新增 flag。保留 v0.6.1 测试。

v0.7.0 兼容：不传 `--ext` 时，监视范围、防抖、`--exclude`、`--initial`、`--then`、`--hash`、`--diff`、人类轨与 JSON `result` 字段集合与 v0.6.2 相同（envelope `version` 升为 `0.7.0`）。`--ext` 不新增 JSON 字段。被滤事件不进入 `--hash` / `--diff` / debounce，不计 `count`，不触发 `--then` / `--once`，不延长防抖。`overflow` / `watch_gone` 与 `--initial` 不受 `--ext` 影响。`--diff` 启动预读仍覆盖监视范围内已有普通文件，`--ext` 不是读取隔离。不按后缀裁剪内核目录注册和目录 rename 维护。不做完整 `.gitignore`、SkipDir、轮询降级、macOS FSEvents。保留 v0.6.2 测试。

v0.7.1 兼容：命令面与 JSON 形状与 v0.7.0 一致（除 envelope `version` 升为 `0.7.1`）。`--ext txt` 与 `--ext=txt` 都是一个后缀；`--exclude *.tmp` 与 `--exclude=*.tmp` 都是一个 glob。重复选项仍追加，不去重规则与 OR 语义不变。原先 `--ext txt <path> --json` 会把路径当成第二个后缀并报缺 path（退出码 2）；现在完成解析，路径不存在则为 **4** / `not_found`。后缀字符集、大小写、最后后缀、rename、exclude 优先，以及 glob 的 `path.Match` 语义都不变。不新增 flag。保留 v0.7.0 测试。

v0.8.0 兼容：不传 `--poll` 时，Windows 仍是 `read_directory_changes`、Linux 仍是 `inotify`，事件 kind、防抖、`--exclude` / `--ext` / `--hash` / `--diff` / `--initial` / `--then` 与 JSON `result` 字段集合与 v0.7.1 相同（envelope `version` 升为 `0.8.0`）。`--poll` 不新增 JSON 字段；使用它时 `backend` 为 `poll`。轮询路径分隔符固定 `/`，且不产出 `renamed`。不自动降级。保留 v0.7.1 测试。

v0.8.1 兼容：仅 Windows `--diff` / `--hash` 文件打开改用允许 `FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE` 的原生句柄，交给 CRT 二进制流管理生命周期。rename 通知可能先于持有 DELETE 访问的句柄关闭；旧 `ifstream` 不共享删除会把允许读取的普通文件误判打开失败。命令面、退出码、JSON 字段集合（除 `version=0.8.1`）、过滤顺序、真正拒读/非文本的省略行为、256 KiB 源上限和4096字节输出上限均不变。Linux 文件读取、原生 rename 与显式 poll 的 deleted+created 均不变；不增加等待、重试或自动降级。确定性回归持有可共享 DELETE 句柄完成 rename 后分别检查正文、SHA-256 与相对启动快照的 diff，并用独占句柄验证真正拒读仍被保留；原 `--ext/--diff/rename` CLI 断言不放宽。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `EventBatch`。每批一个完整 envelope；多批为 JSONL（不包数组） |
| `-q, --quiet` | 只输出结果本身：人类轨每批只打印 `path`（无时间、无 kind）。JSON 轨不受 `-q` 影响。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 人类轨在行尾追加 `backend=<name> count=<n>`。可叠加 `-vv`：stderr 再写监视根、debounce、`recursive=0\|1`、`exclude=<n>`、`ext=<n>`、`hash=0\|1` 与 `diff=0\|1`；使用 `--poll` 时再追加 `poll=<ms>ms`。监视根按人读字段转义。stdout 结果轨结构不受 `-vv` 影响 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3）。颜色仅点缀 `kind` 词，无色时仍打印 kind 文本 |
| `--dry-run` | 有 `--then` 时：仍监视并打印事件，stderr 写 `watchfile: would run: <argv>`，**不 spawn**。`--initial --dry-run` 同样只写 would-run，再进循环。无 `--then` 时为 no-op（监视本身只读） |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `watchfile 0.9.2` |

提供 `--dry-run` 的理由：`--then` 会启动用户命令、修改系统状态（conventions §1.2 / §12）。

### 2.2 工具选项

| Flag | 说明 |
|------|------|
| `<path>` | 必填位置参数。必须在启动时存在（文件或目录）。Windows 同时接受 `/` 与 `\`。空字符串 → **3**。缺省 → **2**。不存在 → **4** |
| `--debounce <duration>` | 尾部防抖，默认 **`300ms`**。`0` / `0ms` / `0s` / `0m` 表示不合并（每条内核事件一批）。必须 ≥ 0。非法格式，或换算后超出 `milliseconds` 可表示范围 → **3** |
| `--once` | 第一批防抖事件输出（并完成可选 `--then`）后退出。`--initial` **不**算一批事件，不满足 `--once` |
| `--timeout <duration>` | **仅与 `--once` 联用** 的等待上限。到期仍无一批可输出事件 → **124**。未配 `--once` → **2**。非法格式，或换算后超出 `milliseconds` 可表示范围 → **3** |
| `--recursive` | 目录目标：监视整棵子树（含启动时已有子目录，以及之后新建的子目录）。文件目标：接受该 flag，**无额外效果**（仍盯父目录 + basename 过滤）。默认关闭。无配对 `--no-recursive` |
| `--exclude <glob>` | **v0.3**。可重复，每次恰好一个 glob。见 §2.2.1。缺省不排除。空模式或 glob 语法非法 → **3**。缺值 → **2**。无短 flag |
| `--ext <suffix>` | **v0.7.0**。可重复，每次恰好一个后缀。见 §2.2.5。缺省不按后缀过滤。空或非法值 → **3**。缺值 → **2**。无短 flag |
| `--initial` | **v0.4**。见 §2.2.2。缺省关闭。无 `--then` 时传此 flag → **2**。无短 flag，无配对 `--no-initial` |
| `--hash` | **v0.5**。见 §2.2.3。缺省关闭。无短 flag，无配对 `--no-hash`，无算法参数（写死 SHA-256） |
| `--diff` | **v0.6**。见 §2.2.4。缺省关闭。无短 flag，无配对 `--no-diff`，无算法/上下文/上限参数（unified + 4096 字节写死） |
| `--poll <interval>` | **v0.8.2**。见 §2.2.6。缺省关闭（走原生后端）。必须 ≥ **50ms**。非法时长、`0` 或小于 50ms → **3**。缺值 → **2**。无短 flag，无 `--no-poll` |
| `--then` | 声明其后 `--` 的 argv 为变化后要跑的命令。每批最多跑一次，等子进程结束再收下一轮。无 `--` 或 `--` 后无命令 → **2**。无 `--then` 却有 `--` 后参数 → **2**。启动失败（找不到命令，或 exec / `CreateProcessW` 失败）→ **4**。已成功启动后的退出码原样保留，含 126/127；`--once` 下该码非 0 → **1**。长跑模式命令失败只写入该批 `then_exit_code` 并继续 |

Duration 格式（waitx 子集，非法 → **3** / `invalid_input`）：非负整数 + 单位 `ms` / `s` / `m`，或单独的 `0`。例：`300ms`、`2s`、`1m`、`0`、`0ms`、`0s`、`0m`。不支持 `1m30s` 组合、不支持小数。`std::stoull` 成功还不够：数值必须能装入 `std::chrono::milliseconds::rep`。`ms` 在构造前与该上限比较；`s` 在乘 1000 之前、`m` 在乘 60000 之前比较。超出一单位、或数字长到 `stoull` 无法表示 → 退出码 **3**。不发生无符号转有符号回绕，也不发生乘法溢出。

规则：

- 文件目标：打开**父目录**的内核监视，只保留 basename 等于目标文件名的事件（Windows 文件名比较不区分大小写；Linux 区分）。`renamed` 只要旧名或新名命中即保留，输出的 `path` 为新名、`old_path` 为旧名。`--recursive` 不改变此过滤。`--exclude` 在此过滤之后、`--ext` 之前再丢弃；`--ext` 再在 `--hash` 之前丢掉后缀不命中的事件；`--hash` 再在 debounce 之前丢弃内容未变事件；`--diff` 在 `--hash` 之后、debounce 之前附带（不丢弃事件）。
- 目录目标（默认）：监视该目录本身，事件 `path` 为直接子项的文件名（含子目录名）；**不**递归深入。
- 目录目标 + `--recursive`：事件 `path` / `old_path` 为相对监视根的相对路径。原生后端分隔符随平台（Windows `\`，Linux `/`）。`--poll` 时两平台都用 `/`（§2.2.6）。不跟随目录符号链接（避免环）。`--exclude` 匹配前再把 `\` 归一为 `/`。
- 缺省启动时不执行 `--then`；有 `--initial` 则在打开监视之后、进入 wait 循环之前用同一 argv 跑一次。
- `--then` **不走 shell**：Windows `CreateProcessW` 搜索 PATH，不包装 `cmd.exe`。Linux 按 execvp 语义搜索 PATH（含 ENOEXEC 回退 /bin/sh），不额外套 shell。
- **Windows argv**：需要加引号的参数（空、含空格 / 制表符 / 引号）按 CommandLineToArgvW 规则转义。引号前的 n 个反斜杠写成 2n+1；结束引号前的 n 个反斜杠写成 2n。不含这些字符的参数原样传递（反斜杠没有结束引号可作用）。子进程看到的 argv 与传入字节一致，包括空参数、空格、嵌入引号、连续反斜杠与尾随反斜杠。
- **Linux 启动与等待**：fork 后用 `O_CLOEXEC` 管道传递 exec 的 errno。读到 EOF 表示 exec 成功，之后只根据 `waitpid` 拿到的该子进程状态解码退出码；`EINTR` 重试，不得把未写出的 status 当成退出码 0。读到 errno 表示启动失败：`ENOENT` 为找不到命令，其它 errno 为无法启动；两者都要回收这个子进程，且**不**采用子进程在 exec 失败时的 `_exit` 码。命令已成功启动后自行退出 126 或 127 时，`started` 为真，`then_exit_code` 为该码，不是 `command_not_found`。
- Ctrl+C / SIGTERM 仍只置停止标志并对监视器 `request_stop`，等待 `--then` 时不因信号伪造退出码，也不另杀子进程。`--debounce` / `--timeout` 的合法范围仍是 v0.6.1。事件 kind 不变。Windows 上 `CreateProcessW` 成功之后仍把进程退出码当作 `then_exit_code`（本来就不会把 126/127 当成找不到命令）。
- 目录监视**根**被删、句柄失效：先输出一批 `deleted`（`path` 为用户给定路径），然后退出 **4**（`watch_gone`）。子目录被删不是 `watch_gone`。`watch_gone` **不**走 `--exclude` / `--ext` / `--hash` / `--diff`。
- 文件目标被删：输出 `deleted`，**继续**盯父目录等待同名重建（`created` / `renamed` 回来）。
- 内核队列溢出时生成一条指向监视根的 `overflow`，跳过 `--exclude` / `--ext` / `--hash` / `--diff`。同批还有其他类型时输出 `kind=mixed`，保留末条路径和 `overflowed=true`。
- `--recursive` 启动 walk / 初始 `add_watch` 因 `ENOSPC`/`EACCES` 失败 → **5** `permission_denied`。运行中补 watch 失败 → 对该路径输出 `overflow`，继续监视。
- `--hash` 读文件失败不是退出码 5；该事件 `hash=null` 并照常输出（不按哈希丢弃）。
- `--diff` 读文件失败 / 非文本不是退出码 5；该事件**省略** `diff` 字段并照常输出。

#### 2.2.1 `--exclude`（v0.3）

口径对齐 sizex / recentx 的 `path.Match`（文档语义，**不复制** Go 源码、不引入 vcpkg glob 库）：

- **匹配算法**：事件相对监视根的路径与 pattern 都先把 `\` 归一为 `/`，再用 Go `path.Match` 语义（`*` / `?` 不跨 `/`；`\` 为转义；字符类 `[...]`）。零新依赖。
- **层级穿透**：对相对路径与裸文件名各匹配一次（OR），以支持 `--exclude "*.tmp"` 丢掉任意深度的 `foo.tmp` / `nested/foo.tmp`。不是完整 `.gitignore`：不做 `**`、不把命中目录当 SkipDir、不卸载内核 watch；子项事件除非自身匹配否则仍会进入。
- **命中行为**：命中则丢弃，**不进入** debounce / `--then`。排除是过滤，不是错误。
- **`renamed`**：`path` 或 `old_path` 任一命中即丢弃。
- **大小写**：一律 **case-sensitive**（即便 Windows 文件系统不敏感）。`--exclude "*.TMP"` 不匹配 `foo.tmp`。
- **多次指定**：可重复，逻辑 OR。每次 `--exclude` 恰好一个 glob；`--exclude=*.tmp` 与 `--exclude *.tmp` 相同。后面的位置路径不属于模式。缺省（flag 未出现）不排除，与 v0.2 兼容。匹配算法不因取值个数限制而改变。
- **校验**：空模式或非法 glob（如未闭合 `[`）→ `error.code="invalid_input"`，退出码 **3**。`--exclude` 缺值 → 退出码 **2**。
- **不排除**：`overflow`、`watch_gone`。

#### 2.2.2 `--initial`（v0.4）

- **时机**：path 校验与 `open_watch` 成功之后、进入 wait 循环之前。argv 与之后事件触发的 `--then` 相同（同一 `run_command` / `--dry-run`）。
- **依赖**：必须同时有 `--then`。无 `--then` → `error.code="usage_error"`，退出码 **2**（发生在打开监视之前）。
- **输出**：不合成事件、不新增 `kind`、成功时不写 JSONL。`--once` 仍等第一批真实文件系统事件。
- **`--dry-run`**：stderr 写 `watchfile: would run: <argv>`，不 spawn，再进循环。
- **找不到命令**：退出码 **4**，`command_not_found`，不进循环。
- **`--once` 下初始 `--then` 非 0**：退出码 **1**，`--json` 时 `ok=false`、`error.code=then_failed`、`result=null`（尚无事件批）。
- **长跑模式初始 `--then` 非 0**：不结束 watchfile，不写 envelope（没有事件批可挂 `then_exit_code`）。
- **缺省**：flag 未出现则与 v0.3 相同，启动不跑 `--then`。

#### 2.2.3 `--hash`（v0.5）

- **算法**：写死 SHA-256；输出小写 hex（64 字符）。无 `--algorithm`，不接受 `--hash sha256` 这类取值。
- **时机**：`--exclude` 之后、debounce / `--then` 之前。读文件是 I/O，禁止当纯函数 mock 掉命令级用例。
- **对象**：把事件 `path` 拼到监视根。仅 **普通文件** 计算哈希。目录、已删除、非普通文件、打开/读失败 → 该事件 `hash` 为 `null`，**不**因哈希丢弃。
- **不过滤**：`overflow`、`watch_gone`（与 `--exclude` 相同，不计算哈希）。
- **`deleted`**：`hash` 为 `null`，并清除该路径在进程内的上次哈希。
- **`renamed`**：对**新路径**计算哈希；清除旧路径记录。比较用新路径的上次成功哈希。
- **过滤规则（随 `--hash` 写死，无独立 flag）**：该路径本次成功哈希与进程内上次成功哈希相同 → 丢弃，不进入 debounce / `--then`。某路径第一次成功哈希仍输出并记住。不预扫目录树、启动时不预哈希。
- **缺省**：flag 未出现则不读文件、不附带 hex、不按内容过滤；JSON `result` 不出现 `hash` 字段。
- **不做**：unified diff、文件正文、把哈希当退出码。

#### 2.2.4 `--diff`（v0.6）

- **形态**：opt-in 有限 unified diff，**不是** git diff 全家桶。无 `diff --git` / index / mode / 二进制 hex / `/dev/null` 新建文件头 / `\ No newline at end of file`。头为 `--- a/<path>` 与 `+++ b/<path>`（path 的 `\` 归一为 `/`），后接标准 `@@` hunk（上下文 3 行）。无短 flag，无 `--algorithm` / `--context` / `--max-bytes`。
- **时机**：`--exclude`、`--ext` 与 `--hash` 过滤后逐事件读取正文，出批时在 `--then` 之前生成末条的差异。`--diff` 不丢弃事件。
- **启动快照**：打开监视成功后、`--initial` 和等待循环之前预读已有普通文件。文件目标只读该文件，目录默认只读直接子项。`--recursive` 遍历子树，不跟随目录符号链接。启动快照不按后缀筛选，递归缓存用完后可略过排在入选范围以外的正文。读失败、非文本和超过单文件上限的正文不入表。
- **对象**：把事件 `path` 拼到监视根。仅两侧都是可解码 UTF-8 的**普通文件**正文时才出现 `diff`。目录、已删除、非普通文件、打开/读失败、含 NUL、非法 UTF-8、单侧快照超过 **256 KiB** → **省略** `diff` 与 `truncated`（不写 `null`、不塞 hex）。
- **省略（契约写死，不写空对象）**：`overflow`、`watch_gone`、目录事件、**新建无旧内容**（进程内该路径尚无上一拍）、**删除无新内容**、二进制 / 无法当 UTF-8 解码。
- **`deleted`**：省略 `diff`，并清除该路径快照。
- **`renamed`**：旧路径快照迁到新路径；对新路径读正文；两侧都有 UTF-8 则产出 diff。
- **上限**：unified **输出**硬上限 **4096 字节**（按 UTF-8 码点边界截断）。超出则截断并设 `truncated=true`；未超出为 `truncated=false`。`truncated` **仅与 `diff` 同时出现**。禁止把整文件正文无上限打到 stdout。
- **缺省**：flag 未出现则不读正文做 diff、不附带 `diff` / `truncated`。
- **组合**：可与 `--hash` / `--once` / `--timeout` / `--recursive` / `--exclude` / `--ext` / `--then` 同时使用。
- **不做**：完整 git diff、把 diff 当退出码、把二进制当 hex dump。

#### 2.2.5 `--ext`（v0.7.0）

后缀白名单，**只过滤事件**。不是完整 `.gitignore`，不按后缀 SkipDir，不卸载内核 watch。

- **形态**：可重复 `--ext <suffix>`，每次恰好一个后缀。`--ext=txt` 与 `--ext txt` 相同。位置路径写在选项前或后，后面还可以再有选项，都不算后缀。`txt` 与 `.txt` 等价。无短 flag。不接受 CSV（`txt,md`），不接受 glob（`*.txt`、`*`、`?`、`[...]`）。
- **字符集**：先去掉至多一个前导 `.`，正文必须是至少 1 个 ASCII 字母、数字、下划线或连字符。空串、单独的 `.`、第二个点（`.txt.`、`..txt`、`txt.md`）、逗号、星号、空格、非 ASCII → `error.code="invalid_input"`，退出码 **3**。`--ext` 缺值 → 退出码 **2**。两类错误都发生在打开监视之前。
- **去重**：按去掉前导点后的正文做精确、大小写敏感去重，保留首次出现顺序。`--ext txt --ext .txt` 留 `txt`；`--ext txt --ext TXT` 两条都留。
- **匹配**：取事件路径的 basename（最后一个 `/` 或 `\` 之后）的最后后缀（最后一个 `.` 之后的正文）。比较是词法、全平台大小写敏感。下列没有后缀，因此不命中：没有 `.` 的名字、basename 以 `.` 开头且后面没有第二个点（`.env`）、点在末尾（`file.`）。点文件若还有后续后缀（`.env.local` 的最后后缀是 `local`）仍按该后缀匹配。不 `stat` 路径，不承诺只筛普通文件：名为 `keep.txt` 的目录同样命中。
- **时机**：`--exclude` 之后、`--hash` / `--diff` / debounce 之前。白名单非空时，未命中的事件丢弃。flag 未出现（白名单为空）则不额外过滤，与 v0.6.2 相同。
- **`renamed`**：`path` 或 `old_path` 任一命中即保留。若任一侧已被 `--exclude` 命中，则先排除，不再因另一侧命中 `--ext` 而保留。
- **不计**：被滤事件不进入 pending，因此不计入 `count`，不触发 `--then` / `--once`，不刷新防抖计时。事件全部被滤时，`--once --timeout` 仍为 **124**。
- **不经过滤**：`overflow`、`watch_gone`。`--initial` 仍在进入 wait 循环之前按 §2.2.2 跑 `--then`，不看后缀。
- **读取范围**：不按后缀减少 Windows `bWatchSubtree` 或 Linux `inotify_add_watch`，不改变目录重命名时对相对路径的维护。无后缀目录创建、移入、改名后仍可监视其中匹配的文件。`--diff` 启动预读也考虑白名单外的普通文件，递归时受同一缓存预算限制。只有通过 `--ext` 的事件才进入随后的 `--hash` 和 `--diff` 捕获。
- **组合**：可与 `--exclude` / `--hash` / `--diff` / `--once` / `--timeout` / `--recursive` / `--then` / `--initial` 同时使用。
- **不做**：完整 `.gitignore`、把命中目录当 SkipDir、按后缀卸载内核监视、自动改走轮询、macOS FSEvents。

#### 2.2.6 `--poll`（v0.8.2）

显式启用轮询后端，供网络盘、容器挂载等原生事件（`ReadDirectoryChangesW` / `inotify`）不可靠或不可用的场景。**不传则仍走原生后端**。不探测文件系统类型，也不在原生打开失败时自动改走轮询。

- **形态**：`--poll <interval>`，每次恰好一个时长，解析与 `--debounce` / `--timeout` 相同（`parse_duration`）。必须 **> 0 且 ≥ 50ms**。`0` / `0ms` / `0s` / `0m`、`1ms`–`49ms`、非法格式、超出 `milliseconds` 可表示范围 → **3** / `invalid_input`。缺值 → **2**。`50ms` 合法。无短 flag，无 `--no-poll`。
- **适用**：单个文件和目录。文件目标只快照该路径本身（事件 `path` 为 basename），不看兄弟项；父目录消失 → `watch_gone`。文件被删除是 `deleted`，继续等待同名重建。目录目标非递归只看第一层子项；`--recursive` 遍历子树，**不跟随目录符号链接**。
- **快照**：打开监视时先拍基线，基线不产出事件。之后每过一个 interval 用 `std::filesystem` 再拍一拍。每条记录是相对监视根的路径 → 类型、大小、mtime；能取到时再加文件 ID（Windows 卷序列号 + 文件索引，Linux `st_dev` + `st_ino`）。某一侧取不到 ID 时，该次比较忽略 ID。相对路径分隔符一律 `/`（Windows 与 Linux 相同）。
- **差异**：同一路径消失 → `deleted`；新出现 → `created`；非目录项的大小、mtime 变化，或两侧都有文件 ID 且 ID 不同 → `modified`。同一拍内顺序固定：全部 `deleted`（路径字典序），然后全部 `created`（字典序），然后全部 `modified`（字典序）。这些 `RawEvent` 进入与原生后端相同的 `--exclude` / `--ext` / `--hash` / `--diff` / 防抖流水线，不另写一套。
- **目录项**：目录只比较存在性与类型。目录自身的 size / mtime / 文件 ID 变化**不**单独产出 `modified`（子项变化由子路径事件表达）。同一路径上类型在文件与目录之间变化 → 一条 `modified`。
- **重命名**：不跨路径配对文件 ID，**不产出 `renamed`**，也不臆造 `old_path`。表现为旧路径 `deleted` + 新路径 `created`。
- **排除与后缀**：`--exclude` 命中的**目录**在遍历时直接跳过（不记录、不进入子孙），以降低开销。仍出现在快照里的文件事件继续交给公共层 `event_excluded`。`--ext` 不参与遍历，只过滤事件。`--diff` 的启动预读范围不因 `--poll` 改变。
- **消失与权限**：监视根不存在，或不再是可列目录 → `watch_gone`（先输出一批 `deleted`，`path` 为用户给定路径，退出 **4**）。列出监视根时权限不足 → **5** / `permission_denied`（打开时或运行中）。遍历中单项在列出后消失：不纳入本拍，对比后成为 `deleted`，并在 `-v` 且非 `-q` 时向 stderr 写 `watchfile: skip <path>: ...`。单项无权限：跳过，若上一拍有该路径则沿用上一拍，同样写 `-v` 诊断，不因此退出。
- **打断**：拍与拍之间的等待可被打断。`request_stop`（Ctrl+C / SIGTERM）以及调用方给出的等待上限（`--timeout` 剩余或防抖剩余）都会提前返回，不必睡满一个 interval。
- **`backend`**：`-v` 与 JSON 均为 `poll`。不新增其它 JSON 字段。
- **限制**：检测延迟由 mtime 分辨率与 interval 共同决定；同一拍内先改后改回（大小、mtime、类型、文件 ID 都回到上一拍）会漏检；条目数增加时开销线性增长。没有内核队列，不产出 `overflow`。
- **组合**：与 `--recursive` / `--exclude` / `--ext` / `--hash` / `--diff` / `--initial` / `--debounce` / `--once` / `--timeout` / `--then` / `--dry-run` 同时使用时，这些 flag 的语义与原生后端相同。
- **不做**：自动降级、完整 `.gitignore`、macOS FSEvents、臆造 `renamed`。

### 2.3 人类轨

默认一行一批：

```
14:21:12.104  modified  config.json
14:21:14.921  renamed   config.json -> config.old.json
```

时间为本地 `HH:mm:ss.fff`。`renamed` 用 `old -> new`；其它 kind 只打 `path`。传 `--hash` 且该批有 hex 时，在 path 后追加 `hash=<hex>`（与 JSON 同源）；`hash` 为 null 时不加该段。传 `--diff` 且该批有 `diff` 字段时：若 `diff` 非空，事件行之后紧跟 unified 文本，人读标题转义路径；若 `truncated=true` 再打一行 `truncated=true`。`diff` 为空字符串时不追加块。

规则：

- `-q` 只打印该批原始 `path` 并追加换行，即使传了 `--hash` 或 `--diff` 也不附加信息。
- `-v`：行尾追加 `backend=read_directory_changes count=3`（Linux 为 `backend=inotify`；`--poll` 时为 `backend=poll`）。`--hash` 的 hex 在 verbose 段之前；`--diff` 正文在整行之后。
- 失败且尚未进入监视环（退出码 2/3/4/5，以及 `--once --timeout` 的 124）：人类轨不写 stdout；错误写 stderr。`--json` 仍输出 envelope。`--once` 下 `--initial` 的 `--then` 非 0（退出码 1）同样：人类轨不写 stdout。
- `--once` 成功：stdout 恰好一批（可能 JSONL 一行；人类轨可能多行，因 diff 块）。
- 不把颜色当作唯一信息。

### 2.4 stdin

不适用。不从 stdin 读路径列表，也不把 `-` 当路径。见 §6。

### 2.5 示例即契约（`--help` 内嵌，每条都有对应测试）

日常任务 A：新建一个空临时工作目录，在其中 `mkdir watchfile-demo`，两个终端均以该工作目录为 cwd。终端 A 运行 `watchfile watchfile-demo --once --timeout 8s`；终端 B 在 8 秒内用 PowerShell `Set-Content watchfile-demo/probe.txt changed`，或 POSIX sh `printf changed > watchfile-demo/probe.txt`。预期 A 输出 probe.txt 事件并退出 0；未触发仍为 124。

日常任务 B：沿同一准备目录，终端 A 在 Windows 运行 `watchfile watchfile-demo --ext txt --once --timeout 8s --then -- cmd.exe /d /c "echo changed>watchfile-demo-marker.txt"`，Linux 运行 `watchfile watchfile-demo --ext txt --once --timeout 8s --then -- sh -c 'printf changed > watchfile-demo-marker.txt'`。终端 B 先写 noise.log，再写 keep.txt：PowerShell 用 `Set-Content watchfile-demo/noise.log noise; Set-Content watchfile-demo/keep.txt changed`；POSIX sh 用 `printf noise > watchfile-demo/noise.log; printf changed > watchfile-demo/keep.txt`。只写 noise 时进程继续且标记不存在；命中 txt 后输出事件、退出 0，cwd 标记正文为 changed。显式启动 shell 仅为本例重定向，Watchfile 本身不套 shell。

进程结束后，仅清理本例创建的目录和标记：PowerShell `Remove-Item watchfile-demo -Recurse; Remove-Item watchfile-demo-marker.txt -ErrorAction SilentlyContinue`；POSIX sh `rm -r watchfile-demo; rm -f watchfile-demo-marker.txt`。`tests/watchfile/help_tasks.py` 逐条实跑相同 argv、隔离 cwd 和单次触发，检查事件、期限、噪声未触发、标记正文与退出码；注册为完整 CTest 的 `watchfile_help_tasks`。以下十条旧示例保留为有界负例。

示例 1 — 空闲超时（测试把 cwd 设到隔离临时目录，避免主仓抖动）：

```bash
watchfile . --once --timeout 200ms
# → stderr: 超时说明；stdout 空
# → 退出码 124
```

示例 2 — JSON 超时 envelope：

```bash
watchfile . --json --once --timeout 200ms
# → stdout: 单个 JSON envelope，ok=false，error.code=timeout
# → 退出码 124
```

示例 3 — 路径不存在：

```bash
watchfile no-such-watchfile-path
# → stderr: 路径不存在；stdout 空
# → 退出码 4
```

示例 4 — `--recursive` 空闲超时（证明 flag 可解析；测试同样隔离临时目录）：

```bash
watchfile . --recursive --once --timeout 200ms
# → stderr: 超时说明；stdout 空
# → 退出码 124
```

示例 5 — `--exclude` 空闲超时（证明 flag 可解析；必须能结束）：

```bash
watchfile . --exclude "*.tmp" --once --timeout 200ms
# → stderr: 超时说明；stdout 空
# → 退出码 124
```

示例 6 — `--initial` 无 `--then`（必须能结束）：

```bash
watchfile . --initial --once --timeout 200ms
# → stderr: 用法错误（--initial 需要 --then）；stdout 空
# → 退出码 2
```

示例 7 — `--hash` 空闲超时（证明 flag 可解析；必须能结束）：

```bash
watchfile . --hash --once --timeout 200ms
# → stderr: 超时说明；stdout 空
# → 退出码 124
```

示例 8 — `--diff` 空闲超时（证明 flag 可解析；必须能结束）：

```bash
watchfile . --diff --once --timeout 200ms
# → stderr: 超时说明；stdout 空
# → 退出码 124
```

示例 9 — `--ext` 空闲超时（证明 flag 可解析；必须能结束）：

```bash
watchfile . --ext txt --once --timeout 200ms
# → stderr: 超时说明；stdout 空
# → 退出码 124
```

示例 10 — `--poll` 空闲超时（证明 flag 可解析且等待可被 `--timeout` 打断；测试把 cwd 设到隔离临时目录）：

```bash
watchfile . --poll 100ms --once --timeout 200ms
# → stderr: 超时说明；stdout 空
# → 退出码 124
```

另有命令级 I/O 测试（非 help 原文）：在临时目录启动 `--once --timeout 8s`，测进程写入文件后断言人类轨与 `--json` 同源；已有子树写入 `nested/probe.txt`（无 `--recursive` 超时 124，有则看到事件）；启动后再新建子目录并写入，断言 Linux/Windows 均补上监视；`--exclude "*.tmp"` 先写 `noise.tmp` 不应结束，再写 `keep.txt` 才输出且 path 含 `keep.txt`；`--once --timeout 200ms --initial --then --` 合法命令 → **124**（先进循环再超时）；`--initial --then --` 不存在的命令 → **4**（无需写文件）；无 `--initial` 时同样 argv + `--once --timeout 200ms` 仍为 **124**；`--once --initial --then --` 非 0 命令 → **1**，`then_failed` 且 `result=null`；`--hash --json` 写入普通文件后 `result.hash` 为 64 位小写 hex，且人类轨含同一 hex；不传 `--hash` 时 `result` 无 `hash` 字段；先写再 touch 同内容不应结束 `--once`，改内容后才输出；**预置文本文件后 `--diff --once --timeout` 改一行，`result.diff` 与人类轨含该行**；不传 `--diff` 时 `result` 无 `diff` / `truncated`；新建文件无旧内容、二进制文件、删除：省略 `diff`；超 4096 字节截断且 `truncated=true`；`--ext txt` 先写 `noise.log` 不应结束，再写 `keep.txt` 才输出且 path 含 `keep.txt`、不含 `noise.log`；`--ext txt` 与 `--ext .txt` 都接受，`--ext txt,md` / `--ext "*.txt"` / 空值拒绝且不打开监视；`renamed` 从非白名单到白名单、以及从白名单到非白名单都保留；`--exclude` 任一侧命中时即使另一侧命中 `--ext` 仍排除；全过滤时 `--once --timeout` 为 **124**；`--ext` 与 `--once --then` / `--hash` / `--diff` 组合时噪声不触发命令、不产生 hash/diff，命中文件才结束；无后缀目录创建、移入、改名后，其中 `keep.txt` 仍被 `--recursive --ext txt` 看见。`--poll 100ms --once --timeout` 在临时目录分别对创建、修改、删除各跑一次（人类轨与 `--json`）；`--recursive` 子目录事件的 `path` 在 Windows 与 Linux 都含 `/`、不含 `\`；`--ext` 与 `--exclude` 组合时噪声不结束、命中文件才结束且 `backend=poll`；`--poll 0` / 小于 50ms → **3**；不传 `--poll` 的用例仍断言原生 `backend`。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填 watchfile 触发场景，不改写 0–5/124 的含义。

| 退出码 | 含义 | watchfile 触发场景 |
|--------|------|-------------------|
| 0 | 成功 | Ctrl+C 优雅停止；`--once` 收到至少一批事件且 `--then` 未失败（或未使用） |
| 1 | 一般性失败 / 结果为否 | `--once` + `--then` 子进程已启动并以非 0 退出（含 126/127，以及 `--initial` 的初始一次）、事件序列化失败、原成功路径写入或刷新标准流失败 |
| 2 | 用法错误 | 缺 path、未知 flag、`--then` 无 `--` 或无命令、有多余 `--` 参数但无 `--then`、`--timeout` 未配 `--once`、`--exclude` 缺值、`--ext` 缺值、`--initial` 无 `--then` |
| 3 | 输入无效 | `--json` 的监视路径或报告路径编码无效、非法 duration（含超出 `milliseconds` 可表示范围）、空 path、空或非法 `--exclude` glob、空或非法 `--ext` 后缀、`--poll` 为 0 或小于 50ms 或非法时长、macOS 等非目标平台（`unsupported_platform`） |
| 4 | 资源不存在 | path 启动时不存在；`--then` 启动失败（找不到命令，或 exec / `CreateProcessW` 失败，含 `--initial`）；监视根目录被删（`watch_gone`）。已成功启动后退出 126/127 **不是** 4 |
| 5 | 权限不足 | 打不开监视（`CreateFile`/`ReadDirectoryChangesW` 失败，或 `inotify_init`/`inotify_add_watch` 失败，含 `--recursive` 初始 walk 的 `ENOSPC`/`EACCES`）；`--poll` 列出监视根被拒绝 |
| 10-63 | 工具自定义 | 暂无占用（本版不占用自定义段） |
| 124 | 超时 | `--once --timeout` 到期仍无一批可输出事件（被 `--exclude` / `--ext` / `--hash` 丢掉的事件不算；`--initial` 成功跑完 `--then` 也不算一批；`--diff` 不丢弃事件） |

本版实际可能出现的退出码：**0、1、2、3、4、5、124**（本机 Windows 实跑覆盖 0/1/2/3/4/124；5 若无法构造则测试 skip 并注明；macOS 的 3 仅在该平台出现）。

报错策略：

- 用法和参数错误发生在打开监视之前，报告路径编码错误发生在出批时。两者均返回 `result=null`。
- 路径不存在、命令不存在、平台不支持、监视打不开：`result=null`。
- `--once` 下 `--initial` 的 `--then` 非 0：`result=null`，`error.code=then_failed`。
- `--once --timeout` 到期：`result=null`，`error.code=timeout`。
- 长跑模式下 `--then` 非 0：该批 `then_exit_code` 为子进程码，**不**结束 watchfile。长跑模式 `--initial` 的 `--then` 非 0：不写 envelope，继续监视。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。`command` 恒为 `watchfile`。监视流按 JSONL 输出，**每行一个完整 envelope**（每批都是一次独立结果，带 `ok`；不是 stdin 批处理那种裸 result）。

成功示例（一批 `modified`）：

```json
{
  "tool": "watchfile",
  "version": "0.9.2",
  "command": "watchfile",
  "ok": true,
  "result": {
    "time": "2026-09-16T14:21:12.104+08:00",
    "kind": "modified",
    "path": "config.json",
    "old_path": null,
    "count": 3,
    "overflowed": false,
    "backend": "read_directory_changes",
    "then_exit_code": null
  },
  "error": null
}
```

出错示例 — 超时（退出码 124，对应 §2.5 示例 2）：

```json
{
  "tool": "watchfile",
  "version": "0.9.2",
  "command": "watchfile",
  "ok": false,
  "result": null,
  "error": { "code": "timeout", "message": "等待文件变化超时" }
}
```

路径不存在（退出码 4）：`result=null`，`error.code="not_found"`。

用法错误（退出码 2）：`result=null`，`error.code="usage_error"`。

空或非法 `--exclude`（退出码 3）：`result=null`，`error.code="invalid_input"`。

空或非法 `--ext`（退出码 3）：`result=null`，`error.code="invalid_input"`。`--ext` 缺值（退出码 2）：`result=null`，`error.code="usage_error"`。

`--poll` 缺值（退出码 2）：`result=null`，`error.code="usage_error"`。`--poll 0`、小于 50ms 或非法时长（退出码 3）：`result=null`，`error.code="invalid_input"`。

`--once` 下 `--initial` 的 `--then` 非 0（退出码 1）：`result=null`，`error.code="then_failed"`。

### 4.2 result schema

事件对象 `result` 的字段如下。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `time` | string | 否 | 该批冲刷时刻，RFC3339（含偏移与毫秒） |
| `kind` | string | 否 | `created` · `modified` · `deleted` · `renamed` · `overflow` · `mixed` |
| `path` | string | 否 | 末条事件的路径。`renamed` 为新名，队列溢出为监视根，补充监视失败可指向相关子目录。普通文件事件非递归时为直接子项名，递归时相对监视根 |
| `old_path` | string\|null | 是 | 仅 `renamed` 为旧名，其它恒 `null` |
| `count` | integer | 否 | 本批通过过滤的逻辑事件数，按 64 位无符号整数累计，`renamed` 配对计 1 |
| `overflowed` | boolean | 否 | 本批是否收到至少一条 `overflow`。`false` 也不能证明变化完整。轮询后端恒为 `false` |
| `backend` | string | 否 | 不传 `--poll`：Windows `read_directory_changes`，Linux `inotify`。`--poll`：两平台都是 `poll` |
| `hash` | string\|null | 是 | **仅 `--hash` 时出现**。普通文件成功为 SHA-256 小写 hex；否则 `null`。未传 `--hash` 时字段不出现 |
| `diff` | string | 是 | **仅 `--diff` 且两侧均有可解码 UTF-8 正文时出现**。有限 unified 文本（可能为空字符串：内容相同无 hunk）。未传 `--diff`、二进制、目录、新建无旧、删除无新、overflow/watch_gone：字段不出现 |
| `truncated` | boolean | 是 | **仅与 `diff` 同时出现**。unified 输出超过 4096 字节则为 `true` |
| `diff_cache_limited` | boolean | 是 | 仅递归差异缓存曾受限且末条修改或重命名有新正文却无旧快照时为 `true`。此时不输出 `diff` 和 `truncated` |
| `then_exit_code` | integer\|null | 是 | 未使用 `--then`、`--dry-run`、或尚未 spawn 则为 `null`；spawn 成功则为子进程退出码，含成功启动后的 126 与 127 |

`kind` 判定：本批归一后的逻辑事件若全是同一 kind 则用该 kind；`renamed` 配对成功算一种；否则 `mixed`。`mixed` 时 `path` 取本批最后一条逻辑事件的 path，`old_path` 仍为 null。v0.7 **不**把 `--exclude` 模式列表或 `--ext` 后缀列表写入每批 `result`（过滤发生在成批之前，不新增字段）；**不**为 `--initial` 合成 `kind`；未传 `--hash` 时 `result` 不出现 `hash`；未传 `--diff` 或无法配对正文时 `result` 不出现 `diff` / `truncated`。两轨都来自同一个 `EventBatch`。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `serialization_failed` · `unsupported_platform` · `not_found` · `command_not_found` · `then_failed` · `watch_gone` · `permission_denied` · `timeout`

| code | 退出码 | 场景 |
|------|--------|------|
| `usage_error` | 2 | 非法 flag、缺 path、`--then`/`--timeout` 组合错误、`--exclude` 缺值、`--ext` 缺值、`--initial` 无 `--then` |
| `invalid_input` | 3 | 监视路径或报告路径编码无效、空 path、非法 duration（含超出 `milliseconds` 可表示范围）、空或非法 `--exclude` glob、空或非法 `--ext` 后缀、`--poll` 为 0 或小于 50ms 或非法时长 |
| `serialization_failed` | 1 | 路径检查通过后事件仍无法编码为 JSON，`result=null`，命令可能已经执行 |
| `unsupported_platform` | 3 | 非 Windows/Linux（含 macOS） |
| `not_found` | 4 | 启动时 path 不存在 |
| `command_not_found` | 4 | `--then` 启动失败（找不到命令，或 exec / `CreateProcessW` 失败；含 `--initial`）。已成功启动后的退出码不是这个错误 |
| `then_failed` | 1 | `--once` 下 `--then` 子进程已启动并以非 0 退出（含 126/127）。事件批：该行 JSONL `ok=false`，**保留** `result.then_exit_code`。`--initial` 且尚无事件批：`result=null`。长跑模式只记该批、不结束 watchfile |
| `watch_gone` | 4 | 监视**根**目录被删、句柄失效 |
| `permission_denied` | 5 | 无法建立内核监视（含 `--recursive` 初始 walk 失败）；`--poll` 列出监视根被拒绝 |
| `timeout` | 124 | `--once --timeout` 到期无**未排除、未因 `--ext` 丢掉、且未被 `--hash` 丢掉**的事件 |

## 5. 平台与编码规则

内核 API **分文件实现**，禁止在公共头里 `#ifdef` 出一套假的「同一 syscall」。公共层只有 `RawEvent` / `EventBatch`。`--poll` 是另一份后端实现（§5.10），打开时替换内核等待，之后仍把 `RawEvent` 送进同一条公共流水线。`--exclude` 与 `--ext` 是公共层纯函数；原生后端不改内核 watch 集合，也不按后缀裁剪目录注册或目录 rename 维护。`--poll` 遍历时会跳过 `--exclude` 命中的目录（只为降低快照开销），`--ext` 仍然只过滤事件。`--initial` 只复用既有 spawn，不改内核层。`--hash` 在公共层读文件（I/O），不改内核层；SHA-256 用 OpenSSL EVP，**不改 hashx、不复制其源码**。`--diff` 同样在公共层读文件（I/O），自写有限 unified（Myers / 整文件 hunk），**不改 diffline / encx、不复制其源码、不抽 `libs/`**。`--ext` 在 `--hash` / `--diff` 之前过滤，但 `--diff` 启动预读不看后缀。使用 `--poll` 时，`--diff` 启动预读的路径键把 `\` 归一为 `/`，以便对上轮询事件的 `path`；不传 `--poll` 时键与 v0.7.1 相同。

### 5.1 Windows（`watch_win.cpp`）

- 打开监视目录：`CreateFileW` + `FILE_FLAG_BACKUP_SEMANTICS` + `FILE_FLAG_OVERLAPPED`，共享 `FILE_SHARE_READ|WRITE|DELETE`。
- 等待：`ReadDirectoryChangesW`。过滤位：`FILE_NOTIFY_CHANGE_FILE_NAME | DIR_NAME | ATTRIBUTES | SIZE | LAST_WRITE | CREATION`。默认 **不** 设 `bWatchSubtree`；`--recursive` 时 `bWatchSubtree=TRUE`（内核已含子树，新建子目录无需再开句柄）。
- 缓冲约 64 KiB。`ERROR_NOTIFY_ENUM_DIR` 或无法解析的缓冲 → `overflow`。
- 映射（`FILE_NOTIFY_INFORMATION.Action`）：
  - `FILE_ACTION_ADDED` → `created`
  - `FILE_ACTION_REMOVED` → `deleted`
  - `FILE_ACTION_MODIFIED` → `modified`
  - `FILE_ACTION_RENAMED_OLD_NAME` + 随后的 `FILE_ACTION_RENAMED_NEW_NAME` → 一条 `renamed`
- UTF-16 文件名 → UTF-8。`--recursive` 时 `FileName` 已是相对监视根的路径（含 `\`）。Ctrl+C：`SetConsoleCtrlHandler` + `CancelIoEx`。
- 目录句柄失效（根被删）→ `watch_gone`。

### 5.2 Linux（`watch_linux.cpp`）

- `inotify_init1(IN_CLOEXEC | IN_NONBLOCK)` + `inotify_add_watch`。维护 `wd → 相对路径` 映射；根 wd 相对路径为空。
- mask：`IN_CREATE | IN_DELETE | IN_MODIFY | IN_ATTRIB | IN_CLOSE_WRITE | IN_MOVED_FROM | IN_MOVED_TO | IN_DELETE_SELF | IN_MOVE_SELF | IN_Q_OVERFLOW`。
- 默认：只 watch 监视根，不对新建子目录再 `add_watch`。
- `--recursive`：
  - 启动时递归已有子目录（跳过目录符号链接）逐个 `add_watch`。
  - `IN_CREATE|IN_ISDIR` 与目录 `IN_MOVED_TO` 后补 `add_watch`，并立刻扫一眼该目录已有子项（缩小 mkdir 与 add_watch 竞态）。
  - 目录 rename：更新该 wd 及子孙相对路径前缀。
  - 子目录 `IN_IGNORED` **不是** `watch_gone`；仅根 wd 的 `IN_DELETE_SELF` / `IN_IGNORED` / `IN_MOVE_SELF` 才退出 4。
  - 运行中补 watch 失败 → 对该相对路径输出 `overflow`，继续监视。
- 用 `poll` 等待 fd 与超时。
- 映射（`inotify_event.mask`）：
  - `IN_CREATE` → `created`
  - `IN_DELETE` → `deleted`
  - `IN_MODIFY` / `IN_ATTRIB` / `IN_CLOSE_WRITE` → `modified`
  - `IN_MOVED_FROM` + 同 cookie 的 `IN_MOVED_TO` → `renamed`。两条通知可能分属两次读取。若首批读完仍有旧名待配对，在原等待剩余额度内最多再等 5 毫秒、再读 8 个 4096 字节的缓冲区。剩余额度为零时只检查一次已经就绪的数据。已配对的两端共同参与排除和后缀过滤。到达上限仍未配对的旧名按移出处理，输出 `deleted`，迟到的新名按移入处理，输出 `created`。这限制了真实移出的额外等待，也避免连续写入阻止已有事件交付。
  - `IN_Q_OVERFLOW` → `overflow`
  - 根的 `IN_DELETE_SELF` / `IN_IGNORED` / `IN_MOVE_SELF` → `watch_gone`
- 事件 `path` = `join(watch_rel, name)`（`/`）。Ctrl+C：`SIGINT`/`SIGTERM` 置位并靠 `poll` 返回。

### 5.3 macOS 与其它

本版 **非运行目标**。可编译；运行返回 `unsupported_platform`、退出码 **3**。不做 FSEvents。

Linux 本机未实跑时，交叉编译成功 ≠ 运行验证通过，发版报告必须注明。

### 5.4 编码与路径

所有文本按 UTF-8 处理（conventions §4）。Windows 入口将宽命令行转为 UTF-8（与 hashx/headx/encx/proctree 相同）。路径参数在 Windows 上同时接受 `/` 与 `\`。原生后端的 `--recursive` 输出路径分隔符随平台；那些测试不绑死分隔符。`--poll` 的事件路径在 Windows 与 Linux 都使用 `/`，测试绑死分隔符。`--exclude` 匹配前把路径与 pattern 的 `\` 归一为 `/`。`--ext` 只取 basename 的最后后缀，路径分隔符不进入后缀比较。

### 5.5 防抖（纯函数，`debounce.cpp`）

按后端交付顺序增量合并，时间相同也不重排。纯函数按相邻间隔 ≤ debounce 分批，实际监听在每轮等待前检查静默时长。`debounce == 0` 时每条逻辑事件单独一批。超时到来时仍有待输出事件就先出批，否则返回 124。被 `--exclude`、`--ext` 或 `--hash` 丢掉的事件不重置防抖计时，也不计入 `count`。`--diff` 不丢弃事件。`--initial` 的 `--then` 不进入批次。

### 5.6 排除（纯函数，`glob.cpp`）

Go `path.Match` 语义的 C++ 实现（零新依赖）。`validate_exclude_pattern` 在打开监视之前预检；`event_excluded` 在 I/O 环里、`--ext` / debounce 之前调用。文件系统监视仍是 I/O，不得把内核事件当纯函数 mock 掉命令级用例。

### 5.6.1 后缀白名单（纯函数，`ext.cpp`）

`validate_ext_token` / `normalize_extensions` 在打开监视之前预检并精确去重。`basename_last_suffix` 与 `event_ext_allowed` 在 I/O 环里、`--exclude` 之后、`--hash` / `--diff` / debounce 之前调用。白名单为空则放行。`renamed` 任一侧命中即放行。不读取文件类型。`overflow` 与 `watch_gone` 不调用它。

### 5.7 内容哈希（I/O，`content_hash.cpp`）

普通文件流式读入 OpenSSL `EVP_sha256`，输出小写 hex。`HashFilter` 按事件相对路径记住上次成功哈希；同值丢弃。读失败返回 `nullopt`，不丢弃。不是纯函数。

### 5.8 有限 diff（I/O + 纯函数格式化，`content_diff.cpp`）

`read_utf8_text` 读普通文件（拒绝 NUL / 非法 UTF-8 / 超过 256 KiB），不是纯函数。`unified_diff` 把两段 UTF-8 编成有限 unified 字符串并按 4096 字节截断，是纯函数。`DiffStore` 启动 seed + 按路径记住上一拍；无法配对则省略。

### 5.9 `--then` 进程（I/O，`spawn_win.cpp` / `spawn_posix.cpp`）

不走 shell。Windows 把 argv 编成 `CreateProcessW` 命令行时，引号前与结束引号前的反斜杠按 §2 的 CommandLineToArgvW 规则转义。Linux 按 execvp 语义搜索 PATH（含 ENOEXEC 回退 /bin/sh），不额外套 shell。argv[0] 为空串时按 ENOENT 处理。exec 是否成功只看 CLOEXEC 管道里的 errno（EOF = 成功）。`waitpid` 返回该子进程后才解码状态，`EINTR` 重试。只 `waitpid` 自己 fork 的 pid。Ctrl+C 策略不在这一层改变。

### 5.10 轮询后端（`watch_poll.cpp` + 纯函数 `snapshot.cpp`）

仅当传入 `--poll` 时由 `open_watch` 转来这里，不调用 `ReadDirectoryChangesW` / `inotify`。快照差异（新增、删除、大小或 mtime 变化、类型变化、重命名表现为删除 + 新增、排除目录剪枝）是纯函数，单测不碰文件系统。拍下快照、文件 ID 与可中断等待是 I/O。

- 基线在 `open_poll_watch` 成功返回前拍下。`wait` 睡到「下一拍」与调用方超时的较早者；睡醒若还没到下一拍，返回空事件，让外层判断防抖或 `--timeout`。
- 等待在 Windows 上是 `WaitForSingleObject`（`request_stop` 置事件）；在 Linux 上是 `poll` 一个非阻塞自管道（`request_stop` 只做 `write`，可从信号处理函数调用）。Ctrl+C 与外层超时都不必等满 interval。
- 非递归目录只记录第一层。`--recursive` 用 `symlink_status` 识别目录，目录符号链接不进入。`--exclude` 命中的目录不进入。
- 文件 ID 取不到就留空，不因此失败。目录节点不因 size / mtime / ID 产生 `modified`。
- 监视根列出失败：不存在 → `watch_gone`；权限不足 → `permission_denied`。子项错误只跳过并在 `-v` 时诊断。

## 6. 非目标

- ❌ 不做完整 `.gitignore` / nodemon ignore 规则 / 按后缀 SkipDir（v0.3 已做可重复 `--exclude` glob，见 §2.2.1；v0.7 只做事件级 `--ext` 后缀白名单，见 §2.2.5）。
- ❌ 不做把 `--initial` 做成 nodemon 默认；缺省仍不启动即跑。
- ❌ 不做自动降级到轮询（v0.8 只有显式 `--poll`）。不承诺网络文件系统的事件时序，只承诺按 interval 做快照对比。不做跨机器监视。
- ❌ 不做 git diff 全家桶、二进制 hex dump、把整文件正文无上限打到 stdout（v0.6 只做 opt-in 有限 unified，见 §2.2.4）。
- ❌ 不做 stdin 路径列表；不把 `-` 当路径。
- ❌ 不做 macOS FSEvents。
- ❌ 不抽取 `xutils-cpp/libs/`（不改 hashx/headx/encx/proctree/pidofx/ownx/diffline 源码）。
- ❌ 不改 `samples/generate.ps1`、`docs/conventions.md`。
- ❌ 不做 man / shell 补全；不做 AI 增强层。

## 7. 架构

分层对齐 hashx/headx/encx/proctree（conventions §14 的 C++ 翻译）。**不**提取 `libs/`。

```
xutils-cpp/
├─ CMakeLists.txt              # 已接入 apps/watchfile 与 tests/watchfile
├─ vcpkg.json                  # 不追加依赖
├─ apps/watchfile/
│  ├─ CMakeLists.txt
│  └─ src/
│     ├─ main.cpp
│     ├─ cli/                  # CLI11 平坦选项、--then / -- 拆分、--initial、--hash、--diff、--ext、--poll、帮助示例
│     ├─ core/                 # duration/debounce/glob/ext/snapshot 纯函数；watch_* / spawn_* / content_hash / content_diff 读文件为 I/O
│     └─ output/               # 双轨；nlohmann-json 只出现在本层
└─ tests/watchfile/
```

### 7.1 依赖评估

按 [conventions.md §10](../conventions.md) 六列。C++ 线「AOT 兼容性」列填 **N/A**。

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| CLI11 | 平坦 flag | vcpkg `cli11` 已有 2.x | 手工 getopt | conventions §5；不新增 CLI 库 | N/A |
| nlohmann-json | `--json` envelope | vcpkg `nlohmann-json` 已有 3.x | 手写拼接 | 与既有 C++ 工具同源；仅 output 层 | N/A |
| doctest | 单测与命令级驱动 | vcpkg `doctest` 已有 2.x | Catch2 | 与 hashx 一致。**仅测试，不入发布物** | N/A |
| `ReadDirectoryChangesW` | Windows 目录变化 | 系统自带 | `FindFirstChangeNotification`；.NET FileSystemWatcher | 选用该 API；`--recursive` 用 `bWatchSubtree` | N/A |
| `inotify` | Linux 文件事件 | 内核接口 | `fanotify`；libuv | 选用 inotify；递归靠多 wd | N/A |
| OpenSSL | `--hash` SHA-256 | vcpkg `openssl` 已有（hashx 在用） | 手写 SHA-256；Windows CNG | 根 CMake 已 `find_package`；本版仅 watchfile 链接 `OpenSSL::Crypto`，**不改 hashx** | N/A |
| C++20 标准库 | duration / glob / 有限 unified / 容器 | 实现自带 | 新 vcpkg diff 库；diffline | `--diff` 自写有限 unified，零新依赖，**不改 diffline** | N/A |
| `std::filesystem` | `--poll` 快照（类型、大小、mtime） | C++ 标准库 | 新 vcpkg watcher；自动降级 | 选用快照对比；不新增依赖 | N/A |

根 `CMakeLists.txt` 不把新 `find_package` 做成全局依赖。OpenSSL 现同时给 hashx 与 watchfile（各自链接，源码不共享），libiconv 仍只给 encx。本机 `VCPKG_ROOT` 用 scoop vcpkg。Windows 可执行文件链 `shell32`（UTF-8 命令行，同 proctree）。

## 8. 测试计划

对齐 conventions §6 三层。防抖、duration、glob、后缀白名单、`unified_diff` 与快照差异是纯函数；监视、`--then` / `--initial`、`--hash` 读文件、`--diff` 读文件与 `--poll` 的拍下快照必须走真实 I/O，**禁止**把 `ReadDirectoryChangesW` / `inotify` / 文件内容当纯函数 mock 掉命令级用例。`--ext` 的解析与后缀边界用纯函数；过滤噪声、rename、exclude 优先、once/then/hash/diff 组合，以及无后缀目录创建 / 移入 / 改名后仍能看见匹配文件，必须拉起真实 `watchfile`。`--poll` 的创建 / 修改 / 删除、递归子目录、`--ext`/`--exclude` 同样拉起真实 `watchfile`。

### 8.1 核心单元测试

- duration：`300ms`/`2s`/`1m`/`0`/`0ms`/`0s`/`0m` 合法；`ms`/`s`/`m` 恰好落入 `milliseconds::rep`（换算后）合法；超过一单位、超长数字、负数、空、`1.5s`、`1m30s`、未知单位非法。
- debounce=0：三条事件 → 三批。
- debounce=300ms：t=0/50/100 一批；t=0 与 t=400 两批。
- 全 `modified` → kind=`modified`；混 kind → `mixed`。
- `renamed` 带 `old_path`。
- glob：`*` 不跨 `/`；`*.tmp` 命中裸名与 `nested/foo.tmp`；`nested\foo.tmp` 与 `nested/foo.tmp` 等价；`*.TMP` 不匹配 `foo.tmp`；空/`[` 非法；多 pattern OR；`renamed` 一侧命中即排除。
- `--ext`：`txt` 与 `.txt` 规范化后相同并精确去重；`txt` 与 `TXT` 都保留；空、`.`、`..txt`、`txt.md`、`txt,md`、`*.txt`、空格、非 ASCII 非法。最后后缀：`a.b.txt` → `txt`；`.env`、`file.`、`README` 无后缀；`.env.local` → `local`。大小写敏感。`renamed` 任一侧命中即放行；白名单为空则放行。路径分隔符两侧等价，只比较 basename。
- SHA-256：空文件与 `"abc"` 的 NIST 向量；目录 / 缺失路径返回 `nullopt`。
- `HashFilter`：同内容第二次丢弃；改内容后放行；`deleted` 清除记录。
- `unified_diff`：单行替换含 `---` / `+++` / `@@` 与新旧行；相同文本为空字符串且 `truncated=false`；超 4096 字节截断且 `truncated=true`；截断落在 UTF-8 边界。
- `read_utf8_text`：合法 UTF-8 返回正文；目录 / 缺失 / 含 NUL / 非法 UTF-8 / 超过 256 KiB 返回 `nullopt`。
- spawn：真实子进程回显 argv（不套 shell），空参数、空格、嵌入引号、连续反斜杠与尾随反斜杠逐字一致。缺失命令为启动失败。成功启动后 `exit 126` / `exit 127` 保留该退出码。Linux：非停止信号 `SIGUSR1` 打断 `waitpid` 后，子进程再以非 0 退出，结果是该退出码而不是 0；夹具有界，只向自己的父进程发信号，不回收无关进程。
- 快照差异：新增、删除、大小变化、mtime 变化、文件 ID 变化 → 对应 `created` / `deleted` / `modified`。同一路径文件 ↔ 目录 → `modified`。目录 size/mtime 变化不产出 `modified`。两条路径即使文件 ID 相同也是 `deleted` + `created`，没有 `renamed`。`--exclude` 命中的目录及其子孙从快照剪掉，差异里不出现。

### 8.2 命令级（拉起真实 `watchfile`）

- `--help` 文本含十条示例字符串与退出码表。
- §2.5 示例 1：隔离临时目录为 cwd，退出 **124**，stdout 空。
- §2.5 示例 2：同上，`--json`，`ok=false`，`error.code=timeout`。
- §2.5 示例 3：`no-such-watchfile-path` → **4**；`--json` 时 `not_found`。
- §2.5 示例 4：隔离临时目录，`--recursive --once --timeout 200ms` → **124**。
- §2.5 示例 5：隔离临时目录，`--exclude "*.tmp" --once --timeout 200ms` → **124**。
- §2.5 示例 6：`--initial --once --timeout 200ms` → **2**；`--json` 时 `usage_error`。
- §2.5 示例 7：隔离临时目录，`--hash --once --timeout 200ms` → **124**。
- §2.5 示例 8：隔离临时目录，`--diff --once --timeout 200ms` → **124**。
- §2.5 示例 9：隔离临时目录，`--ext txt --once --timeout 200ms` → **124**。
- §2.5 示例 10：隔离临时目录，`--poll 100ms --once --timeout 200ms` → **124**，stdout 空。
- `-V` → `watchfile 0.9.2`。
- Linux 原生监视创建、改名前后两端，含非法字节 `FF` 的路径应退出 3，错误可解析且目录外无执行标记。中文、换行、合法 `U+FFFD` 应原样读回。有无 `--then` 各测一次，命令只为可交付的事件执行一次。另测无效监视路径下的 `--initial`。
- 双平台固定事件源覆盖合并溢出后末条路径非法、仅旧名非法、非法路径被排除。单测验证其他字段序列化异常与诊断含坏字节时仍只写一条失败记录。
- 未知 flag → 2；`--timeout` 无 `--once` → 2；`--then` 无命令 → 2；`--exclude` 缺值 → 2；`--ext` 缺值 → 2；`--initial` 无 `--then` → 2。
- `--debounce -1ms` 或 `abc` → 3。
- `--debounce` / `--timeout`：每种单位恰好可表示与正常值（含 `0` / `0ms` / `0s` / `0m`）被接受（缺失路径仍为 **4** / `not_found`，不打开监视）；超过一单位与超长数字 → **3**，`--json` 时 `invalid_input`、`result=null`。
- 空 path → 3。
- `--exclude ""` 与 `--exclude "["` → **3**；`--json` 时 `invalid_input`。
- `--ext ""`、`--ext .`、`--ext txt,md`、`--ext "*.txt"` → **3**；`--json` 时 `invalid_input`、`result=null`。`--ext txt` 与 `--ext .txt` 配缺失路径仍为 **4**（值已被接受，监视未因后缀校验打开失败）。
- `--ext txt <缺失路径> --json`、`--ext=txt <缺失路径> --json`、路径在 `--ext` 前或后、重复 `--ext txt --ext md`：退出 **4**，`not_found`，`result=null`。路径不被当成第二个后缀。`--ext txt --json`（无 path）仍为 **2** / `usage_error`。`--ext "*.txt" <缺失路径> --json` 与 `--ext=txt,md <缺失路径> --json` 仍为 **3** / `invalid_input`。
- `--exclude *.tmp <缺失路径> --json` 与 `--exclude=*.log <缺失路径> --json` 同样为 **4** / `not_found`。glob 语义不变。
- 临时目录 `--once --timeout 8s --json`，测进程写入文件后 `ok=true`、`kind` 为 `created` 或 `modified`（Windows `backend=read_directory_changes`；Linux `inotify`），`overflowed=false`。`result` **无** `hash` / `diff` / `truncated` 字段。envelope `version` 为 `0.9.2`。
- `--poll 0`、`--poll 0ms`、`--poll 49ms` → **3**，`--json` 时 `invalid_input`。`--poll` 缺值 → **2**。`--poll 50ms` 配缺失路径 → **4**（值已被接受）。
- 临时目录 `--poll 100ms --once --timeout 8s --debounce 0`：创建、修改、删除各一次。人类轨含对应 kind 与 `probe.txt`；`--json` 时 `kind` 精确为 `created` / `modified` / `deleted`，`backend=poll`，`path` 为 `probe.txt`，`old_path` 为 null，无 `hash` / `diff` / `truncated`。`-v` 人类轨含 `backend=poll`。
- `--poll 100ms --recursive`：写入 `nested/probe.txt` 后 `path` 为 `nested/probe.txt`（含 `/`，不含 `\`）。Windows 与 Linux 都如此。
- `--poll` 加 `--ext txt --exclude *.log`：先写 `noise.log` 与 `noise.tmp` 进程仍在，再写 `keep.txt` → **0**，`path` 含 `keep.txt`，`backend=poll`。
- 同上加 `--hash`：`result.hash` 为 64 位小写 hex；人类轨含同一 hex。
- `--hash` I/O 过滤：先写文件（进程仍在），再 touch 同内容仍在，改内容后 `--once` 结束且 hash 变了。
- 预置 `keep.txt` 后 `--diff --once --timeout 8s --json` 改一行：退出 **0**，`result.diff` 含该新行，人类轨同一段；`truncated` 为 false。
- 不传 `--diff`：`result` 无 `diff` / `truncated`。
- `--diff` 写入新建文件（无旧内容）：`result` 无 `diff`。
- `--diff` 写入含 NUL 的二进制：`result` 无 `diff`。
- `--diff` 预置大文本后整文件替换使 unified 超过 4096：`truncated=true` 且 `diff` 字节数 ≤ 4096。
- `--once --then --` 不存在的命令：写入触发后退出 **4**，`command_not_found`。
- `--once --then --` 以非 0 退出的命令 → **1**；`--json` 时该行 `ok=false`、`error.code=then_failed`，`result.then_exit_code` 为子进程码。
- `--once --then --` 命令已成功启动后退出 126 或 127 → **1**，`then_failed`，`result.then_exit_code` 为 126 或 127，不是 `command_not_found`。
- `--once --timeout 200ms --initial --then --` 合法命令（Windows `cmd.exe /c exit 0`；Linux `/bin/true`）→ **124**。
- Linux：临时目录里放无 shebang、可执行的脚本，`--initial --then` 能运行它并写出标记；夹具只使用该临时目录。
- `--initial --then --` 不存在的命令 → **4**（无需写文件）。无 `--initial` 时同样 argv + `--once --timeout 200ms` → **124**。
- `--once --initial --then --` 非 0 命令 → **1**；`--json` 时 `then_failed` 且 `result=null`。
- 非递归回归：预建 `nested/`，不带 `--recursive` 写 `nested/probe.txt` → **124**。
- 已有子树：同样布局 + `--recursive` → **0**，`path` 同时含 nested 与 probe.txt（不绑死分隔符）。
- 新建子目录补 watch：启动 `--recursive --debounce 0 --json`（不用 `--once`），`mkdir child` 再写 `child/probe.txt`，stdout JSONL 含 probe 事件。
- `--exclude "*.tmp"` I/O：先写 `noise.tmp` 进程仍在，再写 `keep.txt` → **0**，path 含 `keep.txt`、不含 `.tmp`。
- `--ext txt` I/O：先写 `noise.log` 进程仍在，再写 `keep.txt` → **0**，path 含 `keep.txt`、不含 `noise.log`；`result` 不新增字段。
- `--ext=txt <目录> --ext md` 与 `<目录> --ext txt --ext=md`：`noise.log` 与 `notes.TXT` 不结束；`keep.md` 与 `keep.txt` 分别结束。并集、大小写敏感与最后后缀语义不变。
- `--exclude *.tmp` 写在路径前：`noise.tmp` 不结束，`keep.txt` 结束。glob 仍是大小写敏感的 `path.Match`。
- `--ext` 后缀边界 I/O：`.env`、尾点、无后缀、大小写不一致的名字不结束 `--once`；随后命中文件才结束。名为 `keep.txt` 的目录也命中（词法，不要求普通文件）。
- `--ext` rename：`noise.log` → `keep.txt` 保留（新名命中）；预置 `keep.txt` 再改名为 `gone.md` 保留（旧名命中）。
- `--ext` 与 `--exclude`：任一侧命中 exclude 时，即使另一侧命中 ext 仍排除；进程在排除后的 rename 上保持运行，直到未被排除且命中 ext 的文件出现。
- Linux 原生监视先排队 127 条短名目录创建事件，再将 `keep.txt` 改名为 `dropped.tmp`。旧名恰好填满第一个缓冲区，下一次读取应配成一次重命名，排除规则能看到两端。另验真实移出在没有后续事件时仍交付一次删除。
- `--ext` 全过滤：只写不命中文件，且 debounce 长于 timeout → **124**（被滤事件不进入 pending，超时不把它们冲刷成成功批）。
- `--ext` + `--once --then`：噪声不跑命令；命中文件后命令跑完，`then_exit_code` 为 0。
- `--ext` + `--hash`：噪声不结束；命中文件的 `result.hash` 为该文件内容的 64 位小写 hex。
- `--ext` + `--diff`：不命中文件的修改不结束、不更新该事件的 diff；命中文件的修改带 `diff`。预置不在白名单内的文本、修改它（事件被滤，启动快照不因这次修改更新），再 rename 成命中后缀：事件保留且 `diff` 相对启动预读，证明 `--ext` 不是读取隔离。
- `--recursive --ext txt`：无后缀目录创建、从监视根外移入、再改名之后，向其中写入 `noise.log` 不结束，写入 `keep.txt` → **0**，path 同时含改名后的目录与 `keep.txt`。Windows 与 Linux 都跑。
- 5（监视失败）无法构造则 skip 并注明。

### 8.3 smoke

`scripts/smoke.ps1`：`ValidateSet` 含 `watchfile`；`-V` 匹配 `0.9.2`、缺失路径 4、`--once --timeout` 124、`--recursive` 空闲 124、本机递归 I/O（预建 `nested` 后写入 `nested/probe.txt`）、`--exclude *.tmp` 过滤噪声后写 `keep.txt` 可结束、`--ext txt` 空闲 124、`--ext txt` 过滤 `noise.log` 后写 `keep.txt` 可结束、无后缀目录创建 / 移入 / 改名后其中 `keep.txt` 可结束、`--once --timeout 200ms --initial --then --` 后接平台空闲命令（Windows `cmd.exe /c exit 0`，POSIX `sh -c "exit 0"`）→ 124、`--hash --once --timeout 8s --json` 写入后可结束且 `hash` 为 64 hex、**预置文本后 `--diff --once --timeout` 改一行可结束且 `diff` 含该行**、`--poll 100ms --once --timeout 200ms` 空闲 124、`--poll 100ms` 在临时目录写入后可结束且 `backend` 为 `poll`。

## 9. 发布

### 9.1 单文件二进制

- 产物：`watchfile.exe` / `watchfile`。win-x64 优先。C++ 不交叉编译作为发布手段。
- `-V/--version` 输出 `watchfile 0.9.2`。
- 语言标准：C++20。

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `watchfile.exe` |
| `linux-x64` | `watchfile` |

### 9.2 v0.8.3 交叉点登记（历史）

| 路径 | 本版改动 |
|------|----------|
| `xutils-cpp/apps/watchfile/**`、`xutils-cpp/tests/watchfile/**` | 输出失败传递与首错停止、同一 core/execute 的内部诊断 driver、两帮助任务与原负例、参数恢复提示和终端状态恢复、版本 0.8.3；目录注册/rename/过滤算法不变 |
| `xutils-cpp/CMakeLists.txt` | 不改 |
| `xutils-cpp/vcpkg.json` | 不改 |
| `scripts/smoke/cases/watchfile.ps1` | 仅本产品版本期望改为 `0.8.3`，保留原事件、过滤、hash/diff/then/轮询断言 |
| `README.md` | 目录表 watchfile 行升到 v0.8.3 |
| `samples/generate.ps1` | 不改 |
| `docs/conventions.md` | 不改 |
| `xutils-dotnet/**`、`xutils-go/**`、既有 C++ 工具源码 | 不碰 |

## 10. 未来演进（先记录，不实现）

| 演进项 | 说明 | 归属 |
|--------|------|------|
| 完整 `.gitignore` | nodemon 生态；`**` / SkipDir | 按需 |
| 自动降级到轮询 | 原生事件失败时自行改走 `--poll` | 不做。v0.8 只提供显式 `--poll` |
| macOS FSEvents | 真运行支持 | 按需 |
| man / completion | 对齐 pathx | 按需 |
