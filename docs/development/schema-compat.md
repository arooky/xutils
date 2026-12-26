# 跨版本 JSON 输出兼容性检查

## 要判断的事

给定同一工具旧版与新版的输出 Schema，检查新版允许的输出是否都能被旧版读取，即新版取值集合是否包含在旧版集合内。旧读者按旧 Schema 严格校验。允许新增字段的旧对象通常可读新增字段，关闭额外属性的旧对象可能拒绝。新版把原来必有的属性改成可选、放宽类型、增加枚举值或扩大范围，都可能让旧读者失败。单独收紧生产者约束通常符合这个方向。

这项检查只涉及机器结果。删除命令、改变退出码、单位、排序和字段含义仍要审阅产品契约与行为测试。根对象明确列举的命令若从新版列表消失，会单独提出复核。新命令若被旧枚举拒绝，确有反例时会报告不兼容。当工具使用不同形式的输出时，每种实际调用都要留样。

## 运行

使用 Python 3.10 或更新版本、仓库[实物验证](output-schemas.md)使用的 jsonschema 4.x（双平台实测版本见下文）和配套的 referencing。脚本不会安装依赖、调用工具、获取 Git 历史或请求网络。按可信的历史与候选产物准备两个本地 Schema 和输出文件，同一对样例使用同一条命令和同一份合成输入。

```sh
python -B scripts/tests/schema-compat.py old.schema.json new.schema.json --json
python -B scripts/tests/schema-compat.py old.schema.json new.schema.json --old-output old.json --new-output new.json --version-policy release --json
python -B scripts/tests/schema-compat.Tests.py
```

实物对照也可以只检验旧契约对新版样例的接受情况。例如在 Bash 中将两个已核实来源的 Jsoncheck 实物放在 `old/` 和 `new/` 下。下面两边都传旧版 Schema，适合新版契约还未冻结时使用。请在独立目录保存输出，避免覆盖已有文件。

```sh
printf '%s' '{"demo":1}' | old/jsoncheck --json - > old.json
printf '%s' '{"demo":1}' | new/jsoncheck --json - > new.json
schema=docs/schemas/jsoncheck-output.schema.json
python -B scripts/tests/schema-compat.py "$schema" "$schema" --old-output old.json --new-output new.json --json
```

例如，用 Windows 版 Jsoncheck 0.10.0 和 0.11.0 处理上述输入，两份结果均通过 0.10 Schema，`sample_pairs=1`。此处结构两边相同，结论只适用于这次调用。验证跨版本的完整契约仍需传入两份不同的 Schema。

可重复提供 `--old-output` 与 `--new-output`，按各自出现顺序一一对应。一个文件只放一个 UTF-8 JSON 值。JSONL 逐行另存后分别检查。先用各自未经改动的 Schema 验证两份样例，样例本身不符是输入错误。再让旧读者读取新样例。样例相符只说明本次观察通过，不能消除未证明的结构差异。报告只给出路径、规则和索引，不回显文件内容。

默认 `--version-policy exact` 保留所有版本约束，包括旧读者对旧版号的固定值要求。显式 `release` 仅针对同工具、根对象必需的 `tool` 与 `version`、直接声明的 `version.const` 为标准三段数字版本的情形。仅在旧读者的副本里把该常量换成新值。被其他位置引用的版本节点不能这样替换。此规则不调整嵌套版本、格式版本、工具、命令、枚举或正则。结果中列出原值及是否实际替换。应用此策略后的结论只适用于愿意按此规则升级版本判断的读者。

## 结果

默认中文文本。`--json` 在标准输出写一个对象，包含 `status`、`exit_code`、`compatible`、`direction`、`version_policy`、`versions`、`checks` 和 `findings`。每条发现有 `code`、`path` 与 `message`。路径使用以 `#` 开头的 JSON Pointer，结构检查指向契约位置，反例指向实例位置。用法错误和帮助由命令行解析器直接处理。

| 退出码 | 状态 | 解释 |
|---|---|---|
| 0 | compatible | 支持范围内有充分的包含关系证据，且所有提供的样例通过 |
| 1 | incompatible | 至少一个新版有效实例被旧读者拒绝，来源为样例或合成探针 |
| 2 | 用法错误 | 缺参数、无效选项或样例数量不相等 |
| 3 | invalid | 无效 JSON、Schema、引用或样例，或非普通文件 |
| 4 / 5 | invalid | 文件缺失或拒绝访问 |
| 10 | review | 缺少包含关系证明，需要人工复核 |

只有 0 和 1 的 `compatible` 是布尔值，其余机器结果为 null。结构风险和反例可同时出现，前者定位疑点，后者决定不兼容。最多显示 50 条结构疑点，`checks.structural_risks` 保留总数。缺少依赖应先准备开发环境。

实物反例的 `code` 为 `sample`。当这份样例恰好只有一项拒绝原因，且根字段 `version` 的三段数字版本与读者要求的三段数字常量不符时，`reason` 为 `version_const`。其他情形为 `contract`，包括同时存在字段结构问题的样例。分类只说明这份样例。遇到真实反例时不再推导整个契约的包含关系。

## 跨版本对照样例

对同一份合成输入分别运行两个版本，分别保存标准输出、标准错误和退出码。表中只列出任务参数，按工具要求启用 JSON 输出。

| 工具 | 调用与合成输入 |
|---|---|
| Emptyx | `--json .`，一个空文件和一个空目录 |
| Recentx | `--json --since 2000-01-01T00:00:00Z .`，一个新文件 |
| Sizex | `--json --read0 -`，标准输入为 `item` 后跟一个 NUL，文件内容为 `abc` |
| Driftx | `diff --json --scope env left.json right.json`，两份相同的 v1 空快照 |
| Logx | `--json --input-format jsonl --stats -`，两行合成日志 |
| Ownx | `--json port PORT`，同一进程在回环地址临时监听的端口 |
| Kvx | `check --template example.env --type PORT:integer --json target.env`，模板和目标分别取 80 和 42 |
| Jsoncheck | `--json -`，标准输入为 `{"demo":1}` |
| Runx | `--json --dry-run -- echo ok`，只预演 |

先用对应版本的契约验证每份样例，再让旧读者读取新输出。样例通过只覆盖列出的调用。静态分析要求复核时，另查新增命令、事件流、失败分支、退出码与字段含义。递归引用必须实际校验样例，确认报告里的 `sample_pairs` 与输入对数一致。

## 分析边界

只处理 Draft 2020-12，省略 `$schema` 时也按此方言校验。按文档内部 JSON Pointer 解析 `$ref`，处理 `~0`、`~1` 与数组下标。拒绝外部引用和悬空指针。动态引用、资源嵌套和超出分析能力的组合进入复核。验证器的注册表禁止外部获取。

先核对实际样例，再展开契约做静态分析。每次检查样例前按真实子实例保守遍历可能分支，限制在 50000 次规则访问和 100 层递归深度内。共享分支的重复访问照计。同一规则在同一实例上循环、递归同时涉及未求值属性或元素、超出上限等情形都转入复核。规则沿实际子实例下降且通过预查，才交给原始契约验证。成功读取有限深度样例仍不能证明任意深度的输出都能被旧读者读取。静态展开遇到循环仍返回复核。

对结构重复使用已解析节点，限制分析深度、工作量和候选数量。结构包含检查限制 12000 次比较，合成实例最多尝试 4096 个。不可无损读取的小数、相邻引用与未求值关键字的作用域变化进入复核。`format` 沿用 jsonschema 的默认注解语义。仅用于受信任的项目契约，运行时间还受正则及第三方验证器影响。

对象按必需属性、已声明属性和额外属性联合判断。数组比较元素与长度，数值比较上下界，字符串比较长度，整数是数值的子集。枚举与常量按 JSON 类型比较。`anyOf` 逐个覆盖新版分支，`allOf` 要求每项旧约束被新约束覆盖。相同判别条件下分别分析 then 与 else。`oneOf`、否定、依赖、复杂数组与正则等只接受可以核实的相同约束或交由复核。对未证明的变化尝试有限反例，只有完整的双重校验能把疑点提升为不兼容。此方法不求解一般的 Schema 等价性，也不验证工具一定会产生某个合成反例。
