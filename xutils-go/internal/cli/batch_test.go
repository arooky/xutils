package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
	"github.com/xutils/xutils-go/internal/output"
)

func setScratch(t *testing.T, dir string) {
	t.Helper()
	for _, key := range []string{"TMPDIR", "TEMP", "TMP"} {
		t.Setenv(key, dir)
	}
}

func TestManifestPreflightAndCleanup(t *testing.T) {
	root := t.TempDir()
	setScratch(t, root)
	long := strings.Repeat("x", maxStdinRecord)
	// 先有不存在的路径，再出现空路径或超限记录。
	for _, tc := range []struct {
		tail string
		code int
	}{
		{"\x00", 3}, {"\x00" + long + "a", 1}, {"last", 4},
	} {
		out, _, code := runStdin(t, "missing\x00"+long+"\x00"+tc.tail, "--read0", "--json", "-")
		var env output.Envelope
		if code != tc.code || json.Unmarshal([]byte(out), &env) != nil || env.Result != nil || env.Error == nil {
			t.Fatalf("错误优先级不符：%d", code)
		}
		if files, err := os.ReadDir(root); err != nil || len(files) != 0 {
			t.Fatalf("暂存泄漏：%v %v", files, err)
		}
	}
	// 小清单不依赖临时区，大清单不能写入时不访问输入路径。
	file := filepath.Join(root, "file")
	writeFileAbs(t, file, 10)
	setScratch(t, file)
	if _, _, code := runStdin(t, file, "-"); code != 0 {
		t.Fatal("小清单不应写磁盘")
	}
	env, _, code := runTopJSON(t, long, "-")
	if code != 1 || env.Error.Code != "io_error" || env.Result != nil {
		t.Fatal("未正确报告暂存故障")
	}
}

func TestManifestRoundtripAndInterruption(t *testing.T) {
	root := t.TempDir()
	setScratch(t, root)
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	path := strings.Repeat("z", maxStdinRecord)
	var s scratch
	defer s.close()
	tail := "x\n\xff"
	if runtime.GOOS == "windows" {
		// 首项已落盘。中间项编码无效时仍须清理，后续读入错误优先。
		for _, tc := range []struct {
			last string
			code int
		}{{"last", 3}, {path + "a", 1}} {
			out, _, code := runStdin(t, path+"\x00"+tail+"\x00"+tc.last, "--read0", "--json", "-")
			entries, err := os.ReadDir(root)
			if code != tc.code || !strings.Contains(out, `"result": null`) || err != nil || len(entries) != 0 {
				t.Fatalf("预检或清理失败 %d %v %v", code, entries, err)
			}
		}
		tail = "x\n\ufffd"
	}
	m, err := readManifest(ctx, &s, strings.NewReader(path+"\x00"+tail+"\x00"), true)
	if err != nil || m.count != 2 || m.data.file == nil || m.data.mem.Len() != 0 {
		t.Fatal(err)
	}
	var got []string
	if e := m.each(ctx, func(p string) *core.Error { got = append(got, p); return nil }); e != nil || len(got) != 2 || got[0] != path || got[1] != tail {
		t.Fatal("清单未保留原字节")
	}
	// 临时区位于被统计的目录内，串行和并行都不能计入自身。
	for _, jobs := range []int{1, 4} {
		rep, e := core.StatPath(root, core.WalkOptions{Jobs: jobs, PrivateDir: s.private})
		if e != nil || rep.Files != 0 || rep.Dirs != 1 || rep.Bytes != 0 {
			t.Fatalf("暂存污染了统计：%+v %v", rep, e)
		}
	}
	cancel()
	if e := m.each(ctx, func(string) *core.Error { t.Fatal("取消后仍在处理"); return nil }); e == nil || e.Code != "io_error" {
		t.Fatal("取消未传播")
	}
	if err := m.data.file.Truncate(1); err != nil {
		t.Fatal(err)
	}
	if e := m.each(context.Background(), func(string) *core.Error { return nil }); e == nil || e.Code != "io_error" {
		t.Fatal("未检测出临时文件截断")
	}
}

func TestBatchMultiPassStableAndWarnings(t *testing.T) {
	ctx := context.Background()
	var s scratch
	defer s.close()
	b := newBatch(&s, Options{Sort: true}, output.HumanOptions{Bytes: true})
	b.body.budget = 256
	const n = blockRows*4 + 5
	var expected [3]strings.Builder
	for i := range n {
		path := strconv.Itoa(i)
		rep := &core.SizeReport{Path: path, Bytes: int64(i % 3)}
		if i == 0 || i == blockRows {
			rep.Errors = []core.WalkError{{Path: path, Message: "跳过"}}
		}
		if err := b.add(rep); err != nil {
			t.Fatal(err)
		}
		fmt.Fprintf(&expected[i%3], "%d\t%s\n", i%3, path)
	}
	if err := b.prepare(ctx); err != nil {
		t.Fatal(err)
	}
	if b.index.file == nil || b.body.file == nil || len(s.files) != 3 || !b.partial {
		t.Fatal("未执行有界归并")
	}
	var out, diag bytes.Buffer
	if err := b.replay(ctx, &diag, true); err != nil {
		t.Fatal(err)
	}
	if diag.String() != "sizex: 警告：跳过 4096（跳过）\nsizex: 警告：跳过 0（跳过）\n" {
		t.Fatal(diag.String())
	}
	if err := b.write(ctx, &out, nil); err != nil {
		t.Fatal(err)
	}
	if out.String() != expected[2].String()+expected[1].String()+expected[0].String() {
		t.Fatal("跨块合并不稳定")
	}
	if err := b.body.file.Truncate(0); err != nil {
		t.Fatal(err)
	}
	if err := b.write(ctx, io.Discard, nil); err == nil {
		t.Fatal("丢失的结果未报错")
	}
}

func TestBatchMatchesPositional(t *testing.T) {
	root := buildTreeFixture(t)
	a := filepath.Join(root, "a.txt")
	paths := []string{a, root, a}
	for _, args := range [][]string{
		{"--json", "--sort", "-d", "2", "--top-files", "2", "--jobs", "4"},
		{"--json", "--follow", "--max-visited", "1", "--sort"},
		{"-b", "--allocated", "--sort", "-d", "1"},
		{"-q", "--top-files", "1"},
	} {
		var out, diag bytes.Buffer
		code := runWith(append(args, paths...), &out, &diag, nil, false, false)
		got, warnings, status := runStdinRaw(t, strings.Join(paths, "\x00"), append(args, "--read0", "-")...)
		if status != code || got != out.String() || warnings != diag.String() {
			t.Fatalf("%q 位置参数与清单不等价：%d/%d %q/%q\n%s\n%s", args, status, code, warnings, diag.String(), got, out.String())
		}
	}
}

func TestBatchDedupAcrossBlocksAndOutputFailure(t *testing.T) {
	dir := t.TempDir()
	a, b := filepath.Join(dir, "a"), filepath.Join(dir, "b")
	writeFileAbs(t, a, 7)
	mustCLIHardlink(t, a, b)
	root := t.TempDir()
	setScratch(t, root)
	list := strings.Repeat(a+"\n", blockRows) + b
	out, diag, code := runStdinRaw(t, list, "--dedupe-hardlinks", "--jobs", "4", "-v", "--bytes", "-")
	if code != 0 || !strings.HasPrefix(out, "7\t"+a+"\n") || !strings.HasSuffix(out, "0\t"+b+"\n") || !strings.Contains(diag, "4097 个路径，4097 文件，0 目录，7 字节，硬链接去重 4096 次") {
		t.Fatalf("跨块硬链接统计不符 %d %s", code, diag)
	}
	failed := &pipelineWriter{}
	var errors bytes.Buffer
	if code := runWith([]string{"--json", "-"}, failed, &errors, strings.NewReader(list), false, false); code != 1 || failed.calls != 1 || strings.Count(errors.String(), "输出错误") != 1 {
		t.Fatalf("首写失败处理异常 %d %d %s", code, failed.calls, errors.String())
	}
	if files, err := os.ReadDir(root); err != nil || len(files) != 0 {
		t.Fatal("失败后未清理临时文件")
	}
}

func TestBatchCanceledBeforeTraversal(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	var out, diag bytes.Buffer
	if code := runContext(ctx, []string{"--json", "-"}, &out, &diag, strings.NewReader("missing"), false, false); code != 1 || !strings.Contains(out.String(), `"result": null`) {
		t.Fatalf("取消时输出错误 %d %s", code, out.String())
	}
}

type cancelAtEOF struct{ cancel context.CancelFunc }

func (r cancelAtEOF) Read([]byte) (int, error) {
	r.cancel()
	return 0, io.EOF
}

func TestCancelAfterSpill(t *testing.T) {
	root := t.TempDir()
	setScratch(t, root)
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	input := io.MultiReader(strings.NewReader(strings.Repeat("z", maxStdinRecord)+"\n"), cancelAtEOF{cancel})
	var out, diag bytes.Buffer
	if code := runContext(ctx, []string{"--json", "-"}, &out, &diag, input, false, false); code != 1 || !strings.Contains(out.String(), "context canceled") {
		t.Fatalf("暂存后取消处理异常 %d %s", code, out.String())
	}
	if files, err := os.ReadDir(root); err != nil || len(files) != 0 {
		t.Fatal("取消后未清理临时文件")
	}
}

// 基准重复同一真实文件，计入读清单、两次路径查询、排序、结果编码及暂存清理。
func BenchmarkMillionPaths(b *testing.B) {
	b.Chdir(b.TempDir())
	if err := os.WriteFile("ff", []byte("x"), 0600); err != nil {
		b.Fatal(err)
	}
	list := strings.Repeat("ff\n", 1_000_000)
	b.ReportAllocs()
	b.ResetTimer()
	for range b.N {
		if code := runWith([]string{"--sort", "--bytes", "-"}, io.Discard, io.Discard, strings.NewReader(list), false, false); code != 0 {
			b.Fatalf("退出码 %d", code)
		}
	}
}
