# urlx · 检查链接里的参数

在本机拆分网址，不发起网络请求。未给出的分量可显示为空。

```sh
urlx "https://user@example.com:8443/api?a=1#result"
```

## 查看查询参数

想看地址、路径和查询参数时，可直接传入完整 URL。引号可以防止 shell 把 & 当作控制符。

```sh
urlx 'https://example.org/docs?q=hello&lang=zh'
```

查看主机、路径和两个查询参数。此操作不会请求网页。

## 核对带转义的地址

```sh
urlx --json 'https://example.org/a%20b?q=1'
```

用机器输出核对路径与查询数据的边界。

## 保留解码后的原始字节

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

## 使用提示

URL 可能包含访问令牌。排错时用无敏感信息的示例，不要分享带真实凭据的链接。

[完整参数、结果与退出码](../../tools/urlx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
