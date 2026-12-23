package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
	"github.com/xutils/xutils-go/internal/output"
)

type cancelOnTrace struct {
	cancel context.CancelFunc
	bytes.Buffer
}

func (w *cancelOnTrace) Write(p []byte) (int, error) {
	if bytes.Contains(p, []byte("排除")) {
		w.cancel()
	}
	return w.Buffer.Write(p)
}

func TestManifestCancelDuringDirectory(t *testing.T) {
	root := buildTreeFixture(t)
	ctx, cancel := context.WithCancel(t.Context())
	defer cancel()
	diag := &cancelOnTrace{cancel: cancel}
	var out bytes.Buffer
	exit := runContext(ctx, []string{"--json", "-vv", "--jobs", "4", "--exclude", "*", "-"},
		&out, diag, strings.NewReader(root+"\n"), false, false)
	var env output.Envelope
	if err := json.Unmarshal(out.Bytes(), &env); err != nil || exit != core.ExitFail || env.OK || env.Result != nil ||
		env.Error == nil || env.Error.Code != core.CodeIOError || !strings.Contains(env.Error.Message, "遍历已取消") {
		t.Fatalf("清单中断未走遍历失败路径：%d %s %s %v", exit, out.String(), diag.String(), err)
	}
}
