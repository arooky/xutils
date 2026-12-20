# 六个跨工具练习

用下面的脚本在临时目录复现任务。先把要用的工具及其依赖放在同一个可信目录。示例假定在仓库根目录运行，`./bin` 是这次要验证的安装目录，系统已有 Python 3 和 Git。

```sh
python scripts/tests/task-chains.py --bin ./bin --output checks.json
python scripts/tests/task-chains.py --bin ./bin --group D01 --group D06 --output selected.json
```

省略 `--group` 会运行六组，可重复指定组号。`--output` 可省略，指定时只创建新文件。脚本逐组显示结果，所有选中组都通过时返回 0，阻塞或失败返回 1。参数错误返回 2。报告只保留组号、执行阶段、工具名、退出码和固定说明，省略路径、摘要值、日志、变量、进程号与命令行。脚本使用系统临时目录，不加载业务配置，不安装工具。

每组先验证上游故障能截断流程，再用成功数据跑完整条链。按步骤检查退出码，部分结果也不能直接交给下游。清单通过原始字节传递，避免文本管道拆分路径。重复消费同一清单时保持工作目录一致。

## D01 提交前检查文件

在仓库根目录按来源选择一条命令。下面生成的清单用 NUL 分隔，适合程序读取。要在终端查看状态和路径，可去掉 `--files-only --existing -0`。

```sh
gitrecent --staged --renames --files-only --existing -0
gitrecent --unstaged --files-only --existing -0
gitrecent --untracked --files-only --existing -0
```

第一条查看暂存区，改名只交出新路径。第二条查看已跟踪文件在暂存后发生的变化。第三条列出没有被忽略的未跟踪文件。三条都只保留当前存在的普通文件。需要核对删除项时，用 `gitrecent --staged --status D --json` 查看原路径。

脚本先等 Gitrecent 成功退出，再把同一份原始字节分别交给 `encx --files0-from - --json` 和 `linex --files0-from - --json`。两个工具都读取**磁盘当前内容**。练习把一行文字暂存后改成三行，同一路径出现在前两份清单里，两次都应读到三行。要检查即将提交的字节，需另行读取索引内容。

练习也保留两个已提交端点的对照。用 `gitrecent --files-only --net --range HEAD~1..HEAD --existing -0` 找出仍存在的净变化文件。空清单应得到零个文件。无效范围或同时指定两个来源时，脚本不会启动下游。清单中的路径也可能敏感。

只查看新增项时给两条 Gitrecent 调用都加 `--status A`。练习将结构化变更路径与给下游使用的 NUL 路径逐项对照。

## D02 检查构建产物

先用 `waitx file artifact.json --stable-for 100ms --interval 25ms --timeout 3s --json` 等待文件稳定。用 `hashx` 核对已知内容的 SHA-256，再让 `jsoncheck --baseline expected.json artifact.json --json` 核对结构。练习中另用缺失文件触发等待超时。

稳定窗口只能说明采样期间未观察到变化。实际使用应由可信来源提供摘要和结构基准，并让生产者完成写入后再交付文件。结构一致不保证字段值正确。

## D03 排查运行环境

用 `runx --context --out record -- …` 启动一次受控程序，读取记录中的平台和程序路径来源。用 `driftx verify --json requirements.json` 检查所需程序和 PATH 条目，再用 `whichx` 核对本次查找结果。最后把 `runx output record --stream stdout --raw` 的字节交给 `logx --input-format jsonl --stats --group-by service --top 1 - --json`。

损坏或缺失记录会阻止后续分析。程序查找只说明当前环境，不能证明过去启动的是同一份程序。日志、命令参数和工作目录均可能含敏感信息，记录只放在私有目录。练习只运行自建命令，不执行记录中的内容。

练习还用 `jsoncheck --quality` 统计日志字段问题，用 Logx 逐项核对无时间命中。另用同名命令记录、两份 Whichx 结果与一份 Driftx 差异报告运行 `runx compare`。两次解析一致，变量状态发生变化，两个结论可以同时成立。原始报告仍可能含路径和变量名，应按私有数据管理。

## D04 盘点清理候选

用 `recentx --type file --top 2 -0 .` 选择最近修改的两个文件。先用 `sizex --read0 --json -` 汇总，再将原始清单交给 `hashx hash --files0-from - --json` 检查内容摘要。练习另选一个不存在的目录验证失败路径。

此流程只列举、统计和读取文件。相同大小不足以证明内容相同，相同摘要也不能判断文件能否删除。脚本不删除业务文件。

## D05 核对本机监听

临时绑定 `127.0.0.1` 的系统分配端口。监听前先核对 `portcheck` 返回未连通，开始监听后再确认连通。用 `ownx` 查询监听者，按名称交给 `pidofx --parent`，从候选中按进程号核对身份，再用 `proctree --pid` 和 `--ancestors` 核对父子关系。

只连接本次练习占用的回环端口。观察过程不向服务发送应用数据，不操作进程。其他用户、容器或权限限制可能影响可见性，缺少权限会单独报告。几次查询并非同一时刻的系统快照。

## D06 验证部署配置

将必需键及类型放入 `rules.json`。用 `kvx check --rules rules.json target.env --json` 检查文件，并保留模板检查作对照。用 `envx --check --non-empty XR_CONFIG --json` 检查进程中的变量，再用 `driftx snapshot --scope env --env-state-only --vars-file vars.txt state.json` 保存状态，`driftx check --use-snapshot-scope --json state.json` 复核。

类型错误的配置应在第一步停止。配置文件不会自动注入环境。仅记录状态时，非空值替换为另一个非空值不会触发变化，移除变量才会报告。键名、主机信息和快照文件仍需妥善保管。
