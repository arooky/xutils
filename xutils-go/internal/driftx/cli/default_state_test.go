package cli

import (
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

func TestDefaultSnapshotAndExplicitValues(t *testing.T) {
	t.Chdir(t.TempDir())
	varsWriteFixture(t, "vars", []byte("CustomChanged\n"))
	for _, test := range []struct {
		name  string
		flags []string
	}{
		{"default", nil}, {"state", []string{"--env-state-only"}},
		{"disabled", []string{"--env-values=false"}}, {"values", []string{"--env-values"}},
	} {
		t.Run(test.name, func(t *testing.T) {
			values := test.name == "values"
			path := test.name + ".json"
			args := append([]string{"snapshot", "--scope", "env", "--vars-file", "vars", path}, test.flags...)
			for _, flags := range [][]string{{"--dry-run", "-vv"}, {"--dry-run", "--json"}, {"--json"}} {
				out, errb, code := runCLIWith(varsValueProbe(false), append(args, flags...)...)
				if code != 0 {
					t.Fatal(code, errb)
				}
				if !values {
					varsAssertNoRawValues(t, out+errb)
				}
			}
			doc, err := core.ReadDocument(path)
			if err != nil || (doc.Schema == core.SnapshotSchema) != values ||
				strings.Contains(string(mustRead(t, path)), "synthetic-left-changed") != values {
				t.Fatalf("格式或字段错误 %v %v", doc, err)
			}
			out, errb, code := runCLIWith(varsValueProbe(true), "check", "--scope", "env", "--vars-file", "vars", "--json", path)
			if values {
				if code != 1 || !strings.Contains(out, "synthetic-right-changed") {
					t.Fatal(code, out, errb)
				}
			} else {
				if code != 0 || !strings.Contains(out, "state_only") {
					t.Fatal(code, out, errb)
				}
				varsAssertNoRawValues(t, out+errb)
			}
		})
	}
}

func TestEnvValuesRequiresSnapshotWithEnv(t *testing.T) {
	t.Chdir(t.TempDir())
	for _, args := range [][]string{
		{"snapshot", "--scope", "path", "new"}, {"snapshot", "--env-state-only", "new"},
		{"diff", "a", "b"}, {"check", "a"}, {"verify", "a"},
	} {
		out, errb, code := runCLIWith(bombProbe(t), append(args, "--json", "--env-values")...)
		if code != 2 || !strings.Contains(out, "usage_error") {
			t.Fatal(args, code, out, errb)
		}
	}
}
