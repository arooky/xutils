package cli

import (
	"encoding/hex"
	"testing"
)

func TestDecodeOutputBytes(t *testing.T) {
	for _, tc := range []struct {
		input, raw, display, hex string
	}{
		{"%E6", "\xe6", "�", "e6"},
		{"%EF%BF%BD", "�", "�", ""},
		{"%E4%B8%AD", "中", "中", ""},
		{"%E4%B8%AD%FF%80A", "中\xff\x80A", "中��A", "e4b8adff8041"},
	} {
		t.Run(tc.input, func(t *testing.T) {
			text, errb, exit := runCLI("decode", "-q", tc.input)
			if exit != 0 || errb != "" || text != tc.raw+"\n" {
				t.Fatalf("exit=%d stdout=%x err=%s", exit, text, errb)
			}
			out, errb, exit := runCLI("--json", "decode", tc.input)
			env := decodeEnvelope(t, out)
			if exit != 0 || errb != "" || !env.OK || env.Command != "decode" || env.Error != nil {
				t.Fatalf("exit=%d out=%s err=%s", exit, out, errb)
			}
			result := env.Result.(map[string]any)
			if result["input"] != tc.input || result["output"] != tc.display || result["output_utf8"] != (tc.hex == "") {
				t.Fatalf("decode=%s", out)
			}
			if tc.hex == "" {
				if _, ok := result["output_hex"]; ok {
					t.Fatalf("合法 UTF-8 不重复输出字节 %s", out)
				}
			} else {
				if result["output_hex"] != tc.hex {
					t.Fatalf("十六进制错误 %s", out)
				}
				raw, err := hex.DecodeString(result["output_hex"].(string))
				if err != nil || string(raw) != tc.raw {
					t.Fatalf("无法恢复原字节 %x: %v", raw, err)
				}
			}
		})
	}
	out, _, exit := runCLI("--json", "encode", "中")
	if exit != 0 || len(decodeEnvelope(t, out).Result.(map[string]any)) != 2 {
		t.Fatalf("encode 应保留原字段 %s", out)
	}
}
