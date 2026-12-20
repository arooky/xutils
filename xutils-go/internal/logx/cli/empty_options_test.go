package cli

import (
	"bytes"
	"strings"
	"testing"
	"time"
)

func TestExplicitEmptyBeforeInput(t *testing.T) {
	for _, flag := range []string{"--level", "--since", "--until", "--timeout", "--idle-timeout"} {
		for _, args := range [][]string{{flag + "="}, {flag, ""}} {
			for _, follow := range []bool{false, true} {
				want, kind := 3, "invalid_input"
				if follow {
					args = append(args, "-f")
				} else if strings.HasSuffix(flag, "timeout") {
					want, kind = 2, "usage_error"
				}
				reader := new(countingReader)
				out, diag, code := runCLIWith(time.Time{}, fakeFollowClock(time.Time{}), reader, append(args, "--json", "-")...)
				if reader.reads != 0 || code != want || !strings.Contains(diag, flag) || (follow && strings.Count(out, "\n") != 1) {
					t.Fatalf("%q 读取 %d 次，退出 %d，%q %q", args, reader.reads, code, out, diag)
				}
				env := decodeEnvelope(t, out)
				if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != kind || !strings.Contains(env.Error.Message, flag) {
					t.Fatalf("%q 错误对象不符 %s", args, out)
				}
			}
		}
	}
}

func TestEmptyOptionPriority(t *testing.T) {
	for _, tc := range []struct{ flags, first string }{
		{"-f --level= --timeout= --idle-timeout=", "--idle-timeout"},
		{"-f --since= --timeout=", "--timeout"},
		{"--since= --level=bad", "bad"},
		{"--until= --since=bad", "bad"},
		{"--level=warn --level= --regex=(", "--level"},
		{"--until= --contains=", "--until"},
	} {
		out, diag, code := runCLI(append(strings.Fields(tc.flags), "no-such-logx-missing.log")...)
		if code != 3 || out != "" || !strings.Contains(diag, tc.first) {
			t.Fatalf("%s 首错不符 %d %q %q", tc.flags, code, out, diag)
		}
	}
	for _, action := range []string{"--help", "--version"} {
		if out, diag, code := runCLI("--level=", "--timeout=", action); code != 0 || out == "" || diag != "" {
			t.Fatalf("%s 短路失效 %d %q %q", action, code, out, diag)
		}
	}
	body := bytes.NewReader([]byte(`{"msg":"命中","key":"","level":"INFO"}`))
	out, diag, code := runCLIStdin(body, "-f", "--timeout=", "--timeout=2s", "--level=", "--level=info", "--input-format=jsonl", "--field", "key=", "-q", "-")
	if code != 0 || out != "命中\n" || diag != "" {
		t.Fatalf("合法空字段或末值失效 %d %q %q", code, out, diag)
	}
}
