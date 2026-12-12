# 机器输出的兼容性验证

把待测的本机可执行文件放在同一目录。使用 Python 3 和带有 Draft 2020-12 支持的 jsonschema 4.x。在仓库根运行下列命令，只验证一个工具时可以加 `--tool logx`。依赖只用于开发测试。测试调用指定的本机二进制，需事先核对来源。

```sh
python -B scripts/tests/output-schemas.py --bin <本机实物目录>
```

| 生产者 | 读取方式 | 判断要点 |
|---|---|---|
| [Runx](../schemas/runx-output.schema.json) | 一次执行、show 或 output 各一个对象 | 预演没有执行时间和退出码。运行失败时可能仍有完整结果。环境和尾段在未请求时省略。磁盘记录另受记录格式约束 |
| [Logx](../schemas/logx-output.schema.json) | 静态输出校验整个对象，跟随模式每行用 `#/$defs/line` | 统计对象不能当作跟随事件。日志输入是否为 JSONL 另由输入选项指定 |
| [Diffline](../schemas/diffline-output.schema.json) | 每次一个对象 | 相同、不同和输入错误分开判断。不同仍有结果，每个差异块的种类与左右行数必须对应 |
| [Jsoncheck](../schemas/jsoncheck-output.schema.json) | 按命令面选择相应结果 | 实际类型中的字符串 `"null"` 表示找到空值，缺失节点没有实际类型 |

测试逐项验证工具名、实物版本、业务退出码与输出结构，另外构造错误类型、遗漏字段、错用场景和矛盾状态。仅解析 stdout，stderr 保留诊断。每个 Schema 使用自身的定义，验证前拒绝外部引用。字段之间的计数关系、排序、文件变化、流转发和保密要求继续由行为测试验证。已有 [Whichx 试点](whichx-json-contract.md) 保持原入口。
