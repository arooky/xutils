package core

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"reflect"
	"runtime"
	"strings"
	"testing"
	"time"
)

type productEnvelope struct {
	Tool    string        `json:"tool"`
	Version string        `json:"version"`
	Command string        `json:"command"`
	OK      bool          `json:"ok"`
	Result  *RecentReport `json:"result"`
	Error   *struct {
		Code string `json:"code"`
	} `json:"error"`
}

// TestOptimizedProduct 只使用显式提供的既有 dist 产物，绝不自行构建。
func TestOptimizedProduct(t *testing.T) {
	binary := os.Getenv("RECENTX_ACCEPT_BINARY")
	if binary == "" {
		t.Skip("发布产物矩阵需显式RECENTX_ACCEPT_BINARY；module测试不冒称产物验收")
	}
	if !filepath.IsAbs(binary) {
		t.Fatal("必须指定绝对dist产物路径")
	}
	image, err := os.ReadFile(binary)
	if err != nil {
		t.Fatal(err)
	}
	before := sha256.Sum256(image)
	t.Logf("产物=%s SHA256=%x 平台=%s/%s", binary, before, runtime.GOOS, runtime.GOARCH)
	assertOrdinaryUser(t)
	cwd := t.TempDir()
	tree := filepath.Join(cwd, "samples", "fixtures", "tree")
	now := time.Now().UTC().Truncate(time.Second)
	rels := []string{"src/main.cpp", "docs/README.md", "src/util.hpp", "build/release-notes.md", "build/Debug/obj/x64/artifacts/app.tar.gz", "src/parser/parser.cpp", "src/parser/lexer/token.cpp"}
	for i, rel := range rels {
		productFile(t, filepath.Join(tree, filepath.FromSlash(rel)), now.Add(-time.Duration(i+1)*4*time.Second), now.Add(-time.Duration(i+1)*8*time.Second))
	}
	// 样例始终在独立cwd中使用帮助内的原样相对路径。
	run := func(t *testing.T, code int, env []string, args ...string) (string, string) {
		t.Helper()
		ctx, cancel := context.WithTimeout(context.Background(), 20*time.Second)
		defer cancel()
		cmd := exec.CommandContext(ctx, binary, args...)
		cmd.Dir = cwd
		cmd.Env = append(os.Environ(), env...)
		var out, errb bytes.Buffer
		cmd.Stdout = &out
		cmd.Stderr = &errb
		err := cmd.Run()
		actual := 0
		if err != nil {
			if e, ok := err.(*exec.ExitError); ok {
				actual = e.ExitCode()
			} else {
				t.Fatal(err)
			}
		}
		t.Logf("cwd=%s 命令=%s %q 子进程环境=%q exit=%d stdout=%q stderr=%q", cwd, binary, args, env, actual, out.String(), errb.String())
		if ctx.Err() != nil {
			t.Fatal("产物命令超时", ctx.Err())
		}
		if actual != code {
			t.Fatalf("退出码=%d，预期=%d", actual, code)
		}
		if strings.Contains(out.String(), "\x1b[") || strings.Contains(errb.String(), "\x1b[") {
			t.Fatal("非TTY/JSON不得含ANSI")
		}
		return out.String(), errb.String()
	}
	decode := func(t *testing.T, args ...string) (productEnvelope, string) {
		t.Helper()
		out, errb := run(t, 0, nil, append([]string{"--json"}, args...)...)
		var env productEnvelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatal(err)
		}
		if !env.OK || env.Error != nil || env.Tool != "recentx" || env.Command != "recentx" || env.Version != Version || env.Result == nil || env.Result.Count != len(env.Result.Files) || errb != "" {
			t.Fatalf("成功JSON契约错误: %s stderr=%s", out, errb)
		}
		return env, out
	}
	t.Run("版本与帮助", func(t *testing.T) {
		out, errb := run(t, 0, nil, "--version")
		if out != "recentx "+Version+"\n" || errb != "" {
			t.Fatal(out, errb)
		}
		help, _ := run(t, 0, nil, "--help")
		if strings.Count(help, "  recentx ") != 13 ||
			!strings.Contains(help, "\n  recentx --since 2026-12-01 --until 2026-12-12 .\n") ||
			!strings.Contains(help, "\n  recentx --since 09:00 --until 12:00 --type file .\n") || !strings.Contains(help, "\n  recentx --zero --top 3 samples/fixtures/tree\n") || !strings.Contains(help, "\n  recentx --top 5 .\n") {
			t.Fatal("用法及十二条帮助示例不符")
		}
	})
	t.Run("当前目录首例", func(t *testing.T) {
		out, errb := run(t, 0, nil, "--top", "5", ".")
		lines := strings.Split(strings.TrimSpace(out), "\n")
		if errb != "" || len(lines) != 5 || !strings.HasSuffix(lines[0], "main.cpp") || !strings.HasSuffix(lines[4], "app.tar.gz") {
			t.Fatalf("最近五个文件的顺序不符：%q %q", out, errb)
		}
	})
	examples := [][]string{{"samples/fixtures/tree"}, {"--json", "--top", "3", "samples/fixtures/tree"}, {"--max-depth", "1", "samples/fixtures/tree"}, {"--exclude", "build", "samples/fixtures/tree"}, {"--group", "samples/fixtures/tree"}, {"--time", "atime", "samples/fixtures/tree"}, {"--group-by", "extension", "samples/fixtures/tree"}, {"--group-by", "directory", "samples/fixtures/tree"}, {"--zero", "--top", "3", "samples/fixtures/tree"}}
	for i, args := range examples {
		t.Run(fmt.Sprintf("帮助例%d", i+1), func(t *testing.T) {
			out, errb := run(t, 0, nil, args...)
			if out == "" || errb != "" {
				t.Fatal("样例必须非空且成功", out, errb)
			}
			switch i {
			case 1:
				var e productEnvelope
				if json.Unmarshal([]byte(out), &e) != nil || e.Result == nil || e.Result.Count != 3 {
					t.Fatal(out)
				}
			case 2:
				if strings.Contains(out, "parser.cpp") || strings.Contains(out, "token.cpp") || !strings.Contains(out, "main.cpp") {
					t.Fatal(out)
				}
			case 3:
				if strings.Contains(out, "release-notes.md") || strings.Contains(out, "app.tar.gz") {
					t.Fatal(out)
				}
			case 8:
				want := ""
				for _, rel := range rels[:3] {
					want += filepath.Join("samples/fixtures/tree", rel) + "\x00"
				}
				if out != want {
					t.Fatalf("NUL 清单 %q，期望 %q", out, want)
				}
			case 6:
				if !strings.Contains(out, ".gz\n") || !strings.Contains(out, "app.tar.gz") {
					t.Fatal(out)
				}
			}
		})
	}
	root := filepath.Join(cwd, "中文 空格 😀")
	records := []struct{ rel, ext string }{{"b/同名.TXT", ".txt"}, {"a/.hidden.txt", ".txt"}, {"b/pack.tar.gz", ".gz"}, {"a/.gitignore", ""}, {"b/readme", ""}, {"a/同名.TXT", ".txt"}, {"root.md", ".md"}, {"a/deep/old.bin", ".bin"}}
	for i, r := range records {
		productFile(t, filepath.Join(root, filepath.FromSlash(r.rel)), now.Add(-time.Duration(i+1)*4*time.Minute), now.Add(-time.Duration(len(records)-i)*4*time.Minute))
	}
	t.Run("三时间字段读回双轨过滤排序", func(t *testing.T) {
		for _, field := range []string{TimeMtime, TimeAtime, TimeCtime} {
			env, raw := decode(t, "--time", field, root)
			expected := map[string]string{}
			for _, r := range records {
				p := filepath.Join(root, filepath.FromSlash(r.rel))
				info, err := os.Lstat(p)
				if err != nil {
					t.Fatal(err)
				}
				mt, at, ct := fileTimes(info)
				stamp := mt
				switch field {
				case TimeAtime:
					stamp = at
				case TimeCtime:
					stamp = ct
				}
				expected[p] = FormatMtime(stamp)
				t.Logf("I/O读回 %s mtime=%s atime=%s ctime=%s", p, FormatMtime(mt), FormatMtime(at), FormatMtime(ct))
			}
			for i, f := range env.Result.Files {
				stamp := f.Stamp
				if field == TimeAtime {
					stamp = f.AtimeStamp
				}
				if field == TimeCtime {
					stamp = f.CtimeStamp
				}
				if stamp != expected[f.Path] || f.Stamp == "" || (field != TimeAtime && f.AtimeStamp != "") || (field != TimeCtime && f.CtimeStamp != "") {
					t.Fatal("时间字段/实际I/O不符", raw)
				}
				if i > 0 {
					prev := env.Result.Files[i-1]
					ps := expected[prev.Path]
					a, _ := time.Parse(time.RFC3339Nano, ps)
					b, _ := time.Parse(time.RFC3339Nano, stamp)
					if b.After(a) || (a.Equal(b) && f.Path < prev.Path) {
						t.Fatal("排序不符", raw)
					}
				}
			}
			human, _ := run(t, 0, nil, "--time", field, root)
			var want strings.Builder
			for _, f := range env.Result.Files {
				fmt.Fprintf(&want, "%s\t%s\n", expected[f.Path], f.Path)
			}
			if human != want.String() {
				t.Fatal("双轨不同源", human, want.String())
			}
			limited, _ := decode(t, "--time", field, "--within", "1h", "--top", "2", root)
			if limited.Result.Count != 2 || !reflect.DeepEqual(limited.Result.Files, env.Result.Files[:2]) {
				t.Fatal("时间窗/top不符")
			}
			zero, diag := run(t, 0, nil, "-q", "-0", "--time", field, "--within", "1h", "--top", "2", root)
			if diag != "" || zero != env.Result.Files[0].Path+"\x00"+env.Result.Files[1].Path+"\x00" {
				t.Fatalf("NUL 时间清单错误 %q %q", zero, diag)
			}
		}
		def, _ := run(t, 0, nil, root)
		explicit, _ := run(t, 0, nil, "--time", "mtime", root)
		if def != explicit {
			t.Fatal("缺省mtime不等价")
		}
		at, _ := decode(t, "--time", "atime", root)
		if filepath.Base(at.Result.Files[0].Path) != "old.bin" {
			t.Fatal("atime必须与mtime反向", at.Result.Files)
		}
		for _, field := range []string{TimeMtime, TimeAtime} {
			e, _ := decode(t, "--time", field, "--within", "10m", root)
			if e.Result.Count != 2 {
				t.Fatal("实际时间窗应留下两项", field, e.Result)
			}
		}
	})
	t.Run("分组与全局过滤", func(t *testing.T) {
		for _, mode := range []string{"legacy", "directory", "extension"} {
			args := []string{"--group"}
			if mode != "legacy" {
				args = []string{"--group-by", mode}
			}
			e, raw := decode(t, append(args, root)...)
			by := GroupByDirectory
			if mode == "extension" {
				by = mode
			}
			// 由固定夹具已知顺序独立构造期望，不复用产品分组算法。
			keys := []string{}
			groups := map[string][]string{}
			for _, r := range records {
				p := filepath.Join(root, filepath.FromSlash(r.rel))
				key := filepath.Dir(p)
				if mode == "extension" {
					key = r.ext
				}
				if _, ok := groups[key]; !ok {
					keys = append(keys, key)
				}
				groups[key] = append(groups[key], p)
			}
			if !e.Result.Group || len(keys) != len(e.Result.Groups) {
				t.Fatal(raw)
			}
			var human, quiet strings.Builder
			for i, g := range e.Result.Groups {
				key := g.Dir
				if mode == "extension" {
					if g.Extension == nil || g.Dir != "" {
						t.Fatal(raw)
					}
					key = *g.Extension
				} else if g.Extension != nil {
					t.Fatal(raw)
				}
				if key != keys[i] || g.Count != len(groups[key]) {
					t.Fatal("首现组序/数量错误", raw)
				}
				title := key
				if mode == "extension" && key == "" {
					title = "(no extension)"
				}
				if i > 0 {
					human.WriteString("\n")
					quiet.WriteString("\n")
				}
				fmt.Fprintln(&human, title)
				fmt.Fprintln(&quiet, title)
				for j, f := range g.Files {
					if f.Path != groups[key][j] {
						t.Fatal("组内顺序错误", raw)
					}
					name := f.Path
					if by == GroupByDirectory {
						name = filepath.Base(name)
					}
					fmt.Fprintf(&human, "%s\t%s\n", f.Stamp, name)
					fmt.Fprintln(&quiet, name)
				}
			}
			if mode == "legacy" && strings.Contains(raw, `"group_by"`) {
				t.Fatal("旧JSON增加字段", raw)
			}
			if mode != "legacy" && e.Result.GroupBy != mode {
				t.Fatal(raw)
			}
			h, _ := run(t, 0, nil, append(args, root)...)
			q, _ := run(t, 0, nil, append(append([]string{"-q", "-vv"}, args...), root)...)
			if h != human.String() || q != quiet.String() {
				t.Fatal("人类/quiet组轨不符", h, q)
			}
			top, _ := decode(t, append(append([]string{}, args...), "--top", "2", root)...)
			if top.Result.Count != 2 {
				t.Fatal("全局top错误")
			}
			sum := 0
			for _, g := range top.Result.Groups {
				sum += g.Count
			}
			if sum != 2 {
				t.Fatal("错误逐组top")
			}
			filtered, _ := decode(t, append(append([]string{}, args...), "--exclude", "b", "--max-depth", "1", root)...)
			if filtered.Result.Count != 4 {
				t.Fatal("过滤后分组错误", filtered.Result)
			}
		}
	})
	t.Run("重复排除深度分隔符大小写", func(t *testing.T) {
		e, _ := decode(t, "--exclude", "b", "--exclude", "*.md", "--max-depth", "1", root)
		if e.Result.Count != 3 || !reflect.DeepEqual(e.Result.Exclude, []string{"b", "*.md"}) {
			t.Fatal(e.Result)
		}
		e, _ = decode(t, "--max-depth", "0", root)
		if e.Result.Count != 1 || filepath.Base(e.Result.Files[0].Path) != "root.md" {
			t.Fatal(e.Result)
		}
		e, _ = decode(t, "--exclude", `a\deep`, root)
		if e.Result.Count != 7 {
			t.Fatal(e.Result)
		}
		e, _ = decode(t, "--exclude", "B", root)
		if e.Result.Count != 8 {
			t.Fatal("排除必须大小写敏感", e.Result)
		}
		if runtime.GOOS == "windows" {
			a, _ := decode(t, root)
			b, _ := decode(t, filepath.ToSlash(root))
			if !reflect.DeepEqual(a.Result.Files, b.Result.Files) {
				t.Fatal("Windows路径分隔符不等价")
			}
		}
	})
	t.Run("空目录和过滤空结果", func(t *testing.T) {
		empty := filepath.Join(cwd, "empty")
		if err := os.Mkdir(empty, 0755); err != nil {
			t.Fatal(err)
		}
		for _, args := range [][]string{{}, {"--group"}, {"--group-by", "directory"}, {"--group-by", "extension"}} {
			for _, path := range []string{empty, root} {
				opts := append([]string{}, args...)
				if path == root {
					opts = append(opts, "--exclude", "*")
				}
				opts = append(opts, path)
				e, raw := decode(t, opts...)
				if e.Result.Count != 0 || !strings.Contains(raw, `"files": []`) {
					t.Fatal(raw)
				}
				if len(args) > 0 && (!strings.Contains(raw, `"groups": []`) || e.Result.Groups == nil) {
					t.Fatal(raw)
				}
				h, errb := run(t, 0, nil, opts...)
				if h != "" || errb != "" {
					t.Fatal(h, errb)
				}
			}
		}
	})
	t.Run("verbose静默颜色", func(t *testing.T) {
		plain, _ := run(t, 0, nil, root)
		for _, env := range [][]string{nil, {"NO_COLOR=1"}} {
			out, errb := run(t, 0, env, "-vv", "--no-color", root)
			if out != plain || !strings.Contains(errb, "visited files=") {
				t.Fatal(out, errb)
			}
		}
		q, errb := run(t, 0, nil, "-q", "-vv", root)
		if strings.Contains(q, "\t") || errb != "" {
			t.Fatal(q, errb)
		}
		_, errb = run(t, 0, nil, "--json", "-vv", root)
		if errb != "" {
			t.Fatal("JSON抑制诊断", errb)
		}
	})
	t.Run("负例双轨", func(t *testing.T) {
		for _, v := range []struct {
			args    []string
			code    int
			machine string
		}{
			{[]string{"--top", "abc"}, 3, "invalid_top"}, {[]string{"--top", "99999999999999999999999"}, 3, "invalid_top"}, {[]string{"--top", "0"}, 3, "invalid_top"}, {[]string{"--top", "10001"}, 3, "invalid_top"},
			{[]string{"--top"}, 2, "usage_error"}, {[]string{"--within", "9999999999d"}, 3, "invalid_within"}, {[]string{"--within", "1h30m"}, 3, "invalid_within"}, {[]string{"--within", "0s"}, 3, "invalid_within"},
			{[]string{"--max-depth", "-1"}, 3, "invalid_max_depth"}, {[]string{"--exclude", "["}, 3, "invalid_exclude"}, {[]string{"--exclude", ""}, 3, "invalid_exclude"},
			{[]string{"--time", "MTIME"}, 2, "usage_error"}, {[]string{"--time", "btime"}, 2, "usage_error"}, {[]string{"--time", ""}, 2, "usage_error"},
			{[]string{"--group-by", "Directory"}, 3, "invalid_group_by"}, {[]string{"--group-by", "ext"}, 3, "invalid_group_by"}, {[]string{"--group-by", ""}, 3, "invalid_group_by"}, {[]string{"--group-by"}, 2, "usage_error"},
			{[]string{"--group=false", "--group-by", "extension"}, 2, "usage_error"}, {[]string{"--group-by", "directory", "--group=false"}, 2, "usage_error"},
			{[]string{"--zero", "--group"}, 2, "usage_error"}, {[]string{"-0", "--group-by", "extension"}, 2, "usage_error"},
			{[]string{"--not-real"}, 2, "usage_error"}, {[]string{"a", "b"}, 2, "usage_error"}, {[]string{""}, 3, "invalid_input"}, {[]string{"  "}, 3, "invalid_input"},
			{[]string{filepath.Join(cwd, "missing")}, 4, "not_found"}, {[]string{filepath.Join(root, "root.md")}, 3, "not_a_directory"},
		} {
			for _, jsonMode := range []bool{false, true} {
				args := append([]string{}, v.args...)
				if jsonMode {
					args = append([]string{"--json"}, args...)
				}
				out, errb := run(t, v.code, nil, args...)
				if !jsonMode && errb == "" {
					t.Fatal("人类负例缺诊断")
				}
				if jsonMode {
					var e productEnvelope
					if json.Unmarshal([]byte(out), &e) != nil || e.OK || e.Result != nil || e.Error == nil || e.Error.Code != v.machine {
						t.Fatal(out)
					}
				} else if out != "" {
					t.Fatal("错误污染stdout", out)
				}
			}
		}
	})
	t.Run("链接非普通文件与不读内容", func(t *testing.T) {
		scan := filepath.Join(cwd, "links")
		outside := filepath.Join(cwd, "link-target")
		writeFile(t, filepath.Join(scan, "real.txt"), "合成结果")
		writeFile(t, filepath.Join(outside, "not-scanned.txt"), "合成链接目标")
		link := filepath.Join(scan, "junction-or-symlink")
		if !makeDirLink(t, link, outside) {
			t.Fatal("链接夹具失败")
		}
		makeNonRegular(t, scan)
		e, _ := decode(t, scan)
		if e.Result.Count != 1 || filepath.Base(e.Result.Files[0].Path) != "real.txt" {
			t.Fatal(e.Result)
		}
		for _, suffix := range []string{"", string(os.PathSeparator)} {
			out, _ := run(t, 3, nil, "--json", link+suffix)
			if !strings.Contains(out, `"not_a_directory"`) {
				t.Fatal(out)
			}
		}
		_, errb := run(t, 0, nil, "-vv", scan)
		if !strings.Contains(errb, "skipped link") {
			t.Fatal(errb)
		}
		noRead := filepath.Join(scan, "real.txt")
		denyFileRead(t, noRead)
		if _, err := os.ReadFile(noRead); !os.IsPermission(err) {
			t.Fatal("必须先证明当前普通用户无法读取内容", err)
		}
		e, _ = decode(t, scan)
		if e.Result.Count != 1 {
			t.Fatal("只需元数据，不应读取内容", e.Result)
		}
	})
	t.Run("顶层与深层权限", func(t *testing.T) {
		scan := filepath.Join(cwd, "permissions")
		writeFile(t, filepath.Join(scan, "ok.txt"), "合成数据")
		locked := filepath.Join(scan, "denied")
		writeFile(t, filepath.Join(locked, "denied.txt"), "合成数据")
		if !tryDenyList(t, locked) {
			t.Fatal("普通用户权限负例准备失败，不允许skip")
		}
		out, errb := run(t, 5, nil, "--json", locked)
		var e productEnvelope
		if json.Unmarshal([]byte(out), &e) != nil || e.Result != nil || e.Error == nil || e.Error.Code != "permission_denied" {
			t.Fatal(out, errb)
		}
		out, errb = run(t, 1, nil, "--json", scan)
		if json.Unmarshal([]byte(out), &e) != nil || e.Result == nil || e.Result.Count != 1 || e.Error == nil || e.Error.Code != "partial_failure" || len(e.Result.Errors) != 1 || e.Result.Errors[0].Code != "permission_denied" {
			t.Fatal(out, errb)
		}
		human, _ := run(t, 1, nil, scan)
		if !strings.Contains(human, "ok.txt") || strings.Contains(human, "denied.txt") {
			t.Fatal(human)
		}
		zero, diag := run(t, 1, nil, "--zero", "--top", "1", scan)
		if zero != filepath.Join(scan, "ok.txt")+"\x00" || !strings.Contains(diag, "部分路径无法读取") {
			t.Fatalf("部分失败清单 %q %q", zero, diag)
		}
		e2, _ := decode(t, "--exclude", "denied", scan)
		if e2.Result.Count != 1 {
			t.Fatal(e2.Result)
		}
		e2, _ = decode(t, "--max-depth", "0", scan)
		if e2.Result.Count != 1 {
			t.Fatal(e2.Result)
		}
	})
	afterImage, err := os.ReadFile(binary)
	if err != nil {
		t.Fatal(err)
	}
	if sha256.Sum256(afterImage) != before {
		t.Fatal("验收期间产物被覆盖")
	}
}

func productFile(t *testing.T, path string, mtime, atime time.Time) {
	t.Helper()
	writeFile(t, path, "仅合成夹具内容：UTF-8\r\n另一行\n")
	if err := os.Chtimes(path, atime, mtime); err != nil {
		t.Fatal("Chtimes失败", err)
	}
	setProductCreation(t, path, atime.Add(-2*time.Minute))
	info, err := os.Lstat(path)
	if err != nil {
		t.Fatal(err)
	}
	m, a, c := fileTimes(info)
	t.Logf("写入=%s mtime请求=%s atime请求=%s；读回mtime=%s atime=%s ctime=%s", path, FormatMtime(mtime), FormatMtime(atime), FormatMtime(m), FormatMtime(a), FormatMtime(c))
	if !m.Equal(mtime) || !a.Equal(atime) {
		t.Skip("文件系统无法精确保存请求时间；已保留实际读回")
	}
}
