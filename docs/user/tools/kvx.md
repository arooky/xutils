# 用 kvx 查配置文件里的键和值

要确认应用的配置文件里写了什么，先在 `app.env` 中保存一行 `DB_HOST=localhost`。不要拿真实密码做练习。

```console
$ kvx get app.env DB_HOST
source   app.env
key      DB_HOST
exists   true
value    localhost
```

同一个键有多次赋值时，`get` 显示最后一次。要确定进程实际继承了什么，再查 [envx](envx.md)。应用加载配置时还可能做变量替换。

如果只想[比较两份配置的键](#对照两份配置只看键和重复次数)，用 `diff --keys-only` 忽略值的变化。部署前可以[按模板检查必需项](#部署前按模板检查)。

## 核对文件结构

```sh
kvx inspect app.env
```

先看键数和键名，再核对拼写和格式。加 `--json` 后，`result.count` 表示不同键的数量，`result.duplicate_count` 表示有重复赋值的键数。

**从 0.12.0 起，检查和普通比较在详细模式、JSON 中也默认隐藏值。** `-v` 在检查时显示最后一次赋值的行号和次数，在普通比较时显示分类计数。键名、来源路径和命令参数仍可能含有私密信息。

只要一个值时用 `kvx get app.env DB_HOST`。原先读取 `entries[].value` 的脚本若需要全部值，请改用 `kvx inspect --reveal --json app.env`。这会把所有配置值写到标准输出，包括密码和令牌。默认省略这些字段，主动取出的空值仍为 `""`。

用 `get --json` 查询时，缺键返回 1，`error.code` 为 `missing_key`，`result.exists` 为 false，`value` 和 `line` 都为 null。文件不存在则返回 4，`error.code` 为 `not_found`，整个 `result` 为 null。

## 对照两份配置，只看键和重复次数

在 `dev.env` 里写两行 `PORT=8000`、`PORT=8001`，在 `prod.env` 里写一行 `PORT=9000`。运行下面任一命令。

```sh
kvx diff --keys-only dev.env prod.env
kvx diff --keys-only --json dev.env prod.env
```

左侧 PORT 出现两次，右侧一次，退出码为 1。删除左侧任意一行后，两份文件的值仍然不同，但键和次数已经相同，退出码为 0。

JSON 的 `only_left` 表示右边缺少的键，`only_right` 表示左边缺少的键。`duplicates` 列出重复键及两边出现次数，缺失的一边计为 0。脚本应读取 `result.identical` 判断是否一致。两边同样重复时，`duplicates` 也会有内容。加 `-q` 看精简文本时，行首 `-` 表示右边缺少，`+` 表示左边缺少，`~` 表示两边都有但次数不同。

`--keys-only` 写在 `diff` 后面，允许 `-v`，不能与 `--reveal` 同用。仍会检查整份配置是否合法。键名可见，值不会写入报告或解析错误。普通 `diff` 会比较值，只有值不同时也返回 1。`diff --json` 中的 `different` 默认只列变化的键。需要其 `left` 和 `right` 原值时明确加 `--reveal`。

## 部署前按模板检查

在空目录中准备两份示例配置。把 `PORT=` 和 `MODE=` 分两行写入 `required.env`，再把 `PORT=8080` 和 `MODE=` 分两行写入 `sample.env`。模板只列出必需键，示例值不参与判定。

```sh
kvx check --template required.env sample.env
kvx check --template required.env sample.env --non-empty --reject-extra --type PORT:integer --json
```

第一条通过，因为两个键都存在且没有重复。第二条返回 1，`result.empty` 中会列出 `MODE`。在 `sample.env` 中改成 `MODE=demo` 后再检查。模板或目标出现重复都算失败，即便两边重复次数相同。默认允许额外键，加 --reject-extra 才会报告。--non-empty 检查模板要求的键，纯空白也算空。

用 --type 键:类型 逐项约束目标最后一次赋值。integer 为有符号 64 位十进制整数，number 为有限数值（支持小数点与指数），boolean 只接受 true 或 false，string 接受任意文本。类型名和键名区分大小写。可给不同键分别指定规则。各格式都按解析后的文本判断，带引号的 "8080" 也能通过 integer 检查。

默认支持 env/INI，另可选 --format toml 或 --format yaml。限定名如 database.port。最多一侧可用 - 从标准输入读取。--format auto 要求两个文件均有已知后缀且方言相同，.env.example 请使用默认格式。检查通过返回 0，未通过返回 1，用法错误返回 2，输入无效返回 3，文件缺失返回 4，权限不足返回 5。

check 在详细模式和 JSON 报告中也会隐藏值，键名仍可见。-q 仅输出 valid 或 invalid。[机器输出契约](../../schemas/kvx-output.schema.json) 也涵盖 inspect、get 与 diff，其中 get 会直接输出请求的值。

## 多次检查共用一份规则

把下面内容保存到 UTF-8 文件 `rules.json`。这份规则只允许 `PORT` 和 `DEBUG` 两个键，要求两者都有值，并分别检查整数和布尔文本。

```json
{"required":["PORT","DEBUG"],"types":{"PORT":"integer","DEBUG":"boolean"},"non_empty":true,"reject_extra":true}
```

在 `app.env` 中分两行写入 `PORT=8080` 和 `DEBUG=false`，运行以下命令。

```text
kvx check --rules rules.json app.env --json
```

检查通过返回 0。把 `DEBUG` 改成 `yes` 后返回 1，`result.type_mismatches` 会指出 `DEBUG` 应为 boolean，报告中没有配置原值。键名可见，请避免把秘密放进键名。

`required` 是必填的键名数组，可以为空。`types` 只能限制已列出的键，类型和模板检查相同。两个布尔开关默认关闭。拒绝未知字段、重复字段、重复键和注释，规则无效返回 3。规则文件不能用 `-`，也不能同时使用模板、命令行类型或检查开关。`--format` 仅指定目标的格式，除 auto 外可用 `-` 作为目标。

## 用文件传入参数

将参数写入 `args.rsp`，在命令行用 `@args.rsp` 读取。嵌套的文件名也从当前工作目录查找。Unix 先进入链接指向的目录再处理 `..`。命令行中 `--` 后的参数按字面传递。不要在响应文件里保存机密值。

一次命令的响应文件合计最多 8 MiB、65,536 个分词、4,096 次引用。重复引用也计入，超限返回 2。遇到限制时可去掉重复引用、缩短清单或分批运行。
