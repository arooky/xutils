package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `urlx — URL/URI 分解器

分解用户给出的一条 URL/URI（scheme/host/port/path/query/fragment）。
不是 curl；只做词法分解，不发请求。

用法：
  urlx [选项] <url>

`

const helpExamples = `示例：
  # 分解含 user / 端口 / query / fragment 的 HTTPS URL
  urlx "https://user@example.com:8443/api?a=1#result"
  #   scheme/user/host/port/path/query/fragment 分量块              退出码 0

  # JSON 机器轨
  urlx --json "https://example.com/search?q=xutils"
  #   {"tool":"urlx","version":"0.1.0","command":"urlx","ok":true,...}

退出码：
  0 成功分解
  2 用法错误（未知 flag、缺参数、多余参数）
  3 输入无效（空字面量、含未编码空白、或无法解析）

`
