# 用 urlx 拆开网址查看路径和参数

把完整网址放在引号里，防止 Shell 将 `&` 当作控制符。下面的命令只解析字符串，不会访问网页。

```console
$ urlx 'https://example.org/docs?q=hello&lang=zh'
scheme: https
host: example.org
port:
path: /docs
query:
  q = hello
  lang = zh
```

这里没有显式指定端口，所以 `port` 为空。想从脚本中只取主机名，可以把结构化结果交给 [jsoncheck](jsoncheck.md)。

```console
$ urlx --json 'https://example.org/docs?q=hello&lang=zh' | jsoncheck --get /result/host -
"example.org"
```

**从 0.12.0 起，分解网址时会用 `***` 代替非空密码。** JSON 和批量 JSONL 的 `input`、`normalized`、`password` 也会同步遮蔽。空密码和没有密码时，`password` 都是空字符串。

`-q` 单独使用会输出可复用的完整地址，可能包含密码。`--json` 和 `-q` 同用时仍是遮蔽后的分解报告。`join`、`set`、`--set` 和编解码会保留转换所需的数据。用户名、路径、查询参数及片段也可能含有令牌。分享前先检查这些字段，避免把真实密码放入命令历史。

## 核对带转义的地址

```sh
urlx --json 'https://example.org/a%20b?q=1'
```

分解文本把字段内的换行、制表符和 ESC 分别显示成 `\n`、`\t` 和 `\x1b`，把原有的反斜杠显示成 `\\`。比较 `?q=first%0Asecond` 和 `?q=first%5Cnsecond` 时，数一数字母 n 前的反斜杠。一个表示真实换行，两个表示原文里有反斜杠和字母 n。

脚本请读取 JSON 或批量 JSONL。用 JSON 解析器解码一次即可区分上述两个值。重复参数保留原顺序，字面加号仍是加号。

## 保留解码后的原始字节

分解报告里的路径或查询值出现 `�` 时，请核对 `input` 或 `raw_query` 中的百分号编码。将相应片段交给 `decode`，可以区分残缺的字节和合法的 U+FFFD。

```sh
urlx --json decode '%E6'
urlx --json decode '%EF%BF%BD'
```

两次的 `output` 都显示为 `�`。第一次只有一个字节，`output_utf8` 为 false，请从 `output_hex` 读取 `e6`。第二次的字符本来就是 `�`，`output_utf8` 为 true，直接读取 `output` 即可。十六进制内容还原后可能包含敏感值，请妥善保管。

## 在当前 Shell 中启用补全

先确认使用的是可信的本地 `urlx`。用 `urlx --completion bash`、`urlx --completion zsh` 或 `urlx --completion pwsh` 查看相应脚本。生成脚本时单独使用该选项。以下命令只在当前会话加载补全。

Bash

```bash
source <(urlx --completion bash)
```

Zsh 如果还未加载补全系统，先运行 `autoload -Uz compinit && compinit`。

```zsh
source <(urlx --completion zsh)
```

PowerShell

```powershell
$script = urlx --completion pwsh
if ($LASTEXITCODE -eq 0) { . ([scriptblock]::Create($script -join "`n")) }
```

输入 `urlx jo` 后按 Tab 补成 `join`。输入 `urlx join --norm` 后按 Tab 补成 `--normalize`。脚本不会拿 URL 或查询参数当候选。Shell 本身仍可能保存输入历史。
