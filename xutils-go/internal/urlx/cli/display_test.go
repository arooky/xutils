package cli

import (
	"strings"
	"testing"
)

func TestDisplayKeepsFieldsOnOneLine(t *testing.T) {
	const source = "https://u%09name:mark%40pass@example.org:443/中%0Aa?k%0D=A+&k%0D=%1B%5B32m#x%E2%80%A8y"
	text, diag, code := runCLI("-vv", "--normalize", source)
	if code != 0 || strings.Contains(text+diag, "mark") || strings.ContainsAny(text+diag, "\t\r\x1b\u2028") {
		t.Fatalf("敏感值或控制字符泄漏 %d %q %q", code, text, diag)
	}
	for _, field := range []string{"user: u\\tname", "password: ***", "path: /中\\na", "  k\\r = A+", "  k\\r = \\x1b[32m", "fragment: x\\u2028y"} {
		if !strings.Contains(text, field+"\n") {
			t.Errorf("缺少 %q，得到 %q", field, text)
		}
	}
	for _, args := range [][]string{{"--json", "--normalize", source}, {"--json", "-q", "--normalize", source}} {
		body, errb, exit := runCLI(args...)
		if exit != 0 || errb != "" || strings.Contains(body, "mark") {
			t.Fatalf("JSON %d %q %q", exit, body, errb)
		}
		r := parseResult(t, decodeEnvelope(t, body))
		if r.Input != strings.Replace(source, "mark%40pass", "***", 1) ||
			!strings.HasPrefix(r.Normalized, "https://u%09name:***@example.org/") || r.User != "u\tname" ||
			r.Path != "/中\na" || len(r.Query) != 2 || r.Query[0].Key != "k\r" || r.Query[0].Value != "A+" ||
			r.Query[1].Value != "\x1b[32m" || r.Fragment != "x\u2028y" {
			t.Fatalf("解码值不符 %+v", r)
		}
	}
	q, _, exit := runCLI("-q", "--normalize", source)
	if exit != 0 || !strings.HasPrefix(q, "https://u%09name:mark%40pass@example.org/") {
		t.Fatalf("精简转换应输出可复用地址 %d %q", exit, q)
	}
}

func TestDisplayDiagnosticsAndJSONLines(t *testing.T) {
	const input = "//user:mark@h/%0A?key=+&key=2\n//user:mark@h/\x1b[31m\n"
	body, diag, code := runCLIStdin(strings.NewReader(input), "--json", "-")
	if code != 3 || strings.Contains(body+diag, "mark") || strings.ContainsRune(body+diag, '\x1b') ||
		strings.Count(body, "\n") != 2 || !strings.Contains(diag, "\\x1b") {
		t.Fatalf("JSONL %d %q %q", code, body, diag)
	}
	lines := decodeJSONL(t, body)
	if len(lines) != 2 || !lines[0].OK || lines[1].OK || parseResult(t, lines[0]).Path != "/\n" {
		t.Fatalf("独立分解行 %q", body)
	}
	for _, url := range []string{"//:mark@host", "https://u:mark@alt@host", "https://u:mark@host/?q=//u:other@example.org"} {
		body, _, code := runCLI("--json", url)
		if code != 0 || strings.Contains(body, "mark") || parseResult(t, decodeEnvelope(t, body)).Password != "***" {
			t.Errorf("userinfo %d %q", code, body)
		}
	}
	for _, url := range []string{"https://u@example.org", "https://u:@example.org", "//host/path"} {
		body, _, code := runCLI("--json", url)
		if code != 0 || parseResult(t, decodeEnvelope(t, body)).Password != "" {
			t.Errorf("空密码 %d %q", code, body)
		}
	}
}
