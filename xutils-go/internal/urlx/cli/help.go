package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.7、§3）。

const helpHeader = `urlx — 拆分网址、编解码和修改查询参数

示例：查看主机、端口、路径和查询参数
  urlx "https://user@example.com:8443/api?a=1#result"
  只在本机解析，不发起网络请求。缺省分量可能为空，请避免输入真实密码。
  分解时用 *** 遮蔽非空密码，文本字段内的换行和控制字符转义显示。
  字面反斜杠显示为 \\，可区分换行 \n 和字面文本 \\n。
  -q 输出完整地址。编解码、join、set 和 --set 也可能保留密码，路径与查询值仍可见。

分解用户给出的一条 URL/URI（scheme/host/port/path/query/fragment），
对字面量做百分号编解码，把相对引用接到 base，或覆盖 query。
Unicode 域名转为 A-label（punycode），JSON 另给 host_unicode。可选 --normalize 剥默认端口。
parse 单独一个 "-" 从 stdin 逐行读 URL。parse 入口可重复 --set 覆盖 query（与动词 set 同源）。

用法：
  urlx [选项] <url>
  urlx [选项] -
  urlx encode <s>
  urlx decode <s>
  urlx join <base> <ref>
  urlx set <url> <key>=<value>...
  urlx --completion bash|zsh|pwsh

`

const helpExamples = `示例：
  # JSON 机器轨
  urlx --json "https://example.com/search?q=xutils"
  #   {"tool":"urlx","version":"0.12.1","command":"urlx","ok":true,...}

  # 百分号编码（空格 → %20）
  urlx encode "中文 文件.txt"
  #   %E4%B8%AD%E6%96%87%20%E6%96%87%E4%BB%B6.txt                    退出码 0

  # 相对路径接到 base
  urlx join "https://example.com/api/" "../users"
  #   https://example.com/users                                      退出码 0

  # 覆盖 query
  urlx set "https://example.com/search?q=old" "q=xutils"
  #   https://example.com/search?q=xutils                            退出码 0

  # 中文域名转 A-label（IDNA）
  urlx --json "https://例子.com/"
  #   result.host=xn--fsqu00a.com  result.host_unicode=例子.com     退出码 0

  # 剥 https 默认端口 443（--normalize；-q 输出 normalized）
  urlx --normalize -q "https://example.com:443/a"
  #   https://example.com/a                                          退出码 0

  # A-label 输入的 ToUnicode 展示
  urlx "https://xn--fsqu00a.com/"
  #   host: xn--fsqu00a.com (例子.com)                               退出码 0

  # stdin 批处理（parse 单独 -；一行一条）
  printf 'https://example.com/\nhttps://example.org/\n' | urlx -
  #   两条与单次 parse 相同的分量块                                  退出码 0

  # stdin --json 为 JSONL（每行一个完整 envelope）
  printf 'https://example.com/\nhttps://example.org/\n' | urlx --json -
  #   JSONL，两行完整 envelope，不包数组                             退出码 0

  # parse 入口 --set 覆盖 query（与动词 set 的 href 相同）
  urlx "https://example.com/search?q=old" --set q=xutils
  #   https://example.com/search?q=xutils                            退出码 0

  # 只打印 Bash 补全脚本，不修改配置
  urlx --completion bash

退出码：
  0 成功分解、编解码、join、set 或生成补全脚本
  1 读 stdin 或写出失败
  2 用法错误（补全类型无效或混用、未知 flag、缺参数、多余参数、- 与位置参数混用、动词混用 --set）
  3 输入无效（空字面量、含未编码空白、无法解析、非法百分号、或非法 IDNA）

`
