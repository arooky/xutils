# Whichx JSON 契约试点

本试点将 Whichx 0.7 已有输出约定保存为 [JSON Schema 2020-12](../schemas/whichx-output.schema.json)，用于校验默认查询、显式 `resolve`、`path` 和 JSONL 单行。试点基于 0.7.0，无新增输出字段、运行时依赖或版本标签。0.7.1 和 0.7.2 沿用同一结构。

## 结构与业务边界

一次查询和 `path --json` 使用 envelope。查询未命中为 `ok=false`、非空查询 result、`not_found` error；输入错误为 null result。`path` 发现缺失或重复目录时仍是 `ok=true`、null error，退出码 1 表达检查结果，Schema 无法替代退出码断言。

多个名称或 stdin 的 JSONL 每行是查询 result，不带 envelope。未命中行没有 error；非法名称行保留 `command`、null `selected`、空候选和 error。使用方应逐行解析，不能将整个流当作一个 JSON 文档。

用法错误走退出码 2 与 stderr，可能没有 JSON stdout；帮助、版本、completion/man 的文本也不属于本 Schema。`--json` 与 `--zero` 互斥，`--quiet` 等组合按[工具设计](../tools/whichx.md)判断，不由 Schema 改变命令行为。

Schema 约束必需字段、类型、已定义枚举、成功/失败结构、未命中候选为空、首候选没有 shadow、stat 两字段同时出现等。它不携带调用参数，因此不能独自判断未请求的 trace/file_version/stat/hash/relative/why 是否错误出现。命令级测试明确核对字段省略、显式 null、顺序、退出码、候选来源和对应 flag；原语义与 golden 测试继续保留。结构校验不证明人类轨与机器轨同源，也不证明全部功能正确。

所有对象默认允许未知扩展字段，方便消费者忽略其不使用的新字段；JSONL 中已保留为 envelope 的 tool/version/ok/result 字段除外。这个读取策略不授权生产者随意改变输出，也不承诺未来任何字段变化都兼容。现行字段省略与语义仍受产品设计、golden 和参数相关断言约束。Schema 不把版本写死为 0.7.0；当前实物版本另与产品版本常量核对，未来不兼容结构仍需更新契约和版本说明。

## 执行与依赖

测试项目固定使用 **JsonSchema.Net 9.7.0**，`PrivateAssets=all`，只存在于 `Whichx.Tests`。产品项目继续使用 System.Text.Json 源生成，验证器不进入运行依赖。使用库的 build/evaluate API，显式指定 Draft 2020-12；Schema 自包含，所有 `$ref` 只引用本文件 `$defs`，测试也检查这一限制。测试不下载 Schema，不设置远端引用获取器。

官方依据：[JsonSchema.Net 用法](https://docs.json-everything.net/schema/basics/)、[固定 NuGet 版本](https://www.nuget.org/packages/JsonSchema.Net/9.7.0)、[JSON Schema 对象约束](https://json-schema.org/understanding-json-schema/reference/object)。依赖恢复仍执行仓库的 NuGet true/all/low 审计，新增测试依赖不获得豁免。

在任务私有固定工具链准备完成后，从工作树根运行：

```text
python scripts/dotnet-toolchain.py --work <私有工具链目录> run -- test xutils-dotnet/tests/Whichx.Tests/Whichx.Tests.csproj -c Release --filter FullyQualifiedName~JsonSchemaContractTests
```

默认调用真实进程内 CLI，并使用统一的环境/Console 锁。设置子进程环境变量 `XUTILS_WHICHX_SCHEMA_EXE` 为本平台、绝对路径的 Whichx Native AOT 实物后，同一组测试改为启动该实物，使用自建 PATH 和候选文件，独立捕获双流和退出码；30 秒超时终止本次进程树。该变量只用于验收，不是产品配置。全 solution、双平台 AOT、smoke 和实际跳过记录见本批记录。

修改 Schema 或输出模型时同时运行正负例。故意损坏的输出必须失败，合法扩展字段和后续 patch 版本样本必须成功；不能仅以“可解析为 JSON”代替契约验证。新增工具接入另按实际输出模型定范围，不直接复制 Whichx 的 JSONL 或错误语义。
