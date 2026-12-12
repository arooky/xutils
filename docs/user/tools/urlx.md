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

## 使用提示

URL 可能包含访问令牌。排错时用无敏感信息的示例，不要分享带真实凭据的链接。

[完整参数、结果与退出码](../../tools/urlx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
