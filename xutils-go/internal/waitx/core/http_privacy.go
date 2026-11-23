package core

import "strings"

// 只遮住URL认证信息的密码，不改变实际请求、普通目标拼写或用户名。
// 按原文本处理也可用于net/url返回的带引号错误消息，避免再次转义或解码。
func redactHTTPText(text string) string {
	search := 0
	for search < len(text) {
		start := strings.Index(text[search:], "://")
		if start < 0 {
			break
		}
		start += search + 3
		end := len(text)
		if n := strings.IndexAny(text[start:], "/?#\r\n\""); n >= 0 {
			end = start + n
		}
		authority := text[start:end]
		if at := strings.LastIndexByte(authority, '@'); at >= 0 {
			if colon := strings.IndexByte(authority[:at], ':'); colon >= 0 {
				text = text[:start+colon+1] + "xxxxx" + text[start+at:]
				end += len("xxxxx") - (at - colon - 1)
			}
		}
		search = end
	}
	return text
}
