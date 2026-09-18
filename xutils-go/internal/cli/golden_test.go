package cli

import (
	"bytes"
	"flag"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"testing"
)

// updateGolden 由 -update 触发，重写 testdata/golden/*.txt（Go golden 测试惯例）。
// 用法：go test ./internal/cli/ -run TestGolden -update
var updateGolden = flag.Bool("update", false, "重写 golden 文件")

// goldenCase 是一条命令级 golden 用例（文档 §8.2：human 与 JSON 轨、各 flag 组合）。
type goldenCase struct {
	name string
	args []string
	json bool // true → 用 JSON 分隔符规范化（Windows 下 JSON 转义为双反斜杠）
	// wantExit 是期望退出码（默认 0）；出错/部分失败 envelope 的 golden 需非 0。
	wantExit int
	// setup 可为 nil；在 buildFixtureChdir 之后追加夹具（如构造祖先环以冻结 partial_failure envelope）。
	setup func(t *testing.T)
}

// TestGolden 逐字冻结命令输出（人类轨与 JSON 轨），覆盖 --max-depth/--sort/--bytes 各组合。
// 用 t.Chdir + 相对路径 "tree" 调用，输出不含绝对路径；分隔符规范化为 '/' 保证跨平台稳定。
func TestGolden(t *testing.T) {
	// 在任何 t.Chdir 之前捕获包目录：buildFixtureChdir 会 chdir 到临时目录，
	// golden 的相对路径必须锚定到包目录，否则会写进临时目录被清理（跨平台稳定）。
	pkgDir, err := os.Getwd()
	if err != nil {
		t.Fatalf("Getwd: %v", err)
	}

	cases := []goldenCase{
		{name: "human_default", args: []string{"tree"}},
		{name: "human_bytes", args: []string{"--bytes", "tree"}},
		{name: "human_depth1", args: []string{"--max-depth", "1", "tree"}},
		{name: "human_depth1_sort", args: []string{"--max-depth", "1", "--sort", "tree"}},
		{name: "human_depth2_sort", args: []string{"--max-depth", "2", "--sort", "tree"}},
		{name: "json_default", args: []string{"--json", "tree"}, json: true},
		{name: "json_depth1_sort", args: []string{"--json", "--max-depth", "1", "--sort", "tree"}, json: true},
		// --bytes 不影响 JSON 轨：bytes 恒为整数、human 恒为可读串（文档 §2.2/§4.2）
		{name: "json_bytes_flag_no_effect", args: []string{"--json", "--bytes", "tree"}, json: true},
		// #13 golden 补齐：depth1+bytes、-q 不影响 JSON 轨、出错 envelope（result=null）、部分失败 envelope。
		{name: "human_depth1_bytes", args: []string{"--max-depth", "1", "--bytes", "tree"}},
		{name: "json_q", args: []string{"--json", "-q", "tree"}, json: true},
		{name: "json_error_not_found", args: []string{"--json", "does-not-exist"}, json: true, wantExit: 4},
		// 祖先环 → 深层跳过 symlink_loop → 部分失败 envelope（ok=false、error.code=partial_failure、errors[] 非空）。
		{name: "json_partial_failure", args: []string{"--json", "-L", "tree"}, json: true, wantExit: 1, setup: setupAncestorLoop},
		// v0.2: --exclude 排除过滤
		{name: "human_exclude", args: []string{"--exclude", "sub", "-d", "1", "tree"}},
		{name: "json_exclude", args: []string{"--json", "--exclude", "sub", "-d", "1", "tree"}, json: true},
		// v0.2: -x/--one-file-system（单设备上等价于无 -x）
		{name: "human_one_fs", args: []string{"-x", "-d", "1", "tree"}},
		{name: "json_one_fs", args: []string{"--json", "-x", "-d", "1", "tree"}, json: true},
		// v0.2: --max-visited 护栏（-L 模式下限制 visited 目录总数）
		{name: "human_max_visited", args: []string{"-L", "--max-visited", "1", "-d", "1", "tree"}, wantExit: 1},
		{name: "json_max_visited", args: []string{"--json", "-L", "--max-visited", "1", "-d", "1", "tree"}, json: true, wantExit: 1},
	}

	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			buildFixtureChdir(t) // 每个子用例独立重建夹具并 chdir
			if c.setup != nil {
				c.setup(t)
			}
			var out, errb bytes.Buffer
			exit := run(c.args, &out, &errb, false, false)
			if exit != c.wantExit {
				t.Fatalf("golden 用例 %s 退出码 = %d, 期望 %d；stderr=%q", c.name, exit, c.wantExit, errb.String())
			}

			got := out.String()
			if c.json {
				got = normalizeJSONSep(got)
				got = normalizeAllocatedBytes(got)
			} else {
				got = normalizeSep(got)
			}

			goldenPath := filepath.Join(pkgDir, "testdata", "golden", c.name+".txt")
			if *updateGolden {
				if err := os.MkdirAll(filepath.Dir(goldenPath), 0o755); err != nil {
					t.Fatalf("MkdirAll: %v", err)
				}
				if err := os.WriteFile(goldenPath, []byte(got), 0o644); err != nil {
					t.Fatalf("写 golden: %v", err)
				}
				t.Logf("已更新 golden：%s", goldenPath)
				return
			}

			wantBytes, err := os.ReadFile(goldenPath)
			if err != nil {
				t.Fatalf("读取 golden 失败（先跑 -update 生成？）：%v", err)
			}
			// 行尾规范化：仓库 core.autocrlf=true 时全新检出的 golden 会是 CRLF，
			// 而程序输出恒为 LF，比对前统一折叠为 LF，避免跨平台/CI 假失败。
			want := normalizeEOL(string(wantBytes))
			if c.json {
				want = normalizeAllocatedBytes(want)
			}
			if got != want {
				t.Errorf("golden 不匹配 %s\n--- 实际 ---\n%s\n--- 期望 ---\n%s", c.name, got, want)
			}
		})
	}
}

// normalizeEOL 把 CRLF/CR 统一折叠为 LF，消除 git autocrlf 与平台换行差异。
func normalizeEOL(s string) string {
	s = strings.ReplaceAll(s, "\r\n", "\n")
	return strings.ReplaceAll(s, "\r", "\n")
}

// setupAncestorLoop 在已 chdir 的夹具里构造 tree/sub/loop 指向祖先 tree 的目录链接（环），
// 使 `--json -L tree` 冻结为 partial_failure envelope（errors[].code=symlink_loop）。
// 目标用绝对路径（Windows junction 要求）；无法构造链接时 t.Skip（该平台不比对这条 golden）。
func setupAncestorLoop(t *testing.T) {
	t.Helper()
	absTree, err := filepath.Abs("tree")
	if err != nil {
		t.Fatalf("Abs: %v", err)
	}
	link := filepath.Join(absTree, "sub", "loop")
	if !makeDirLink(t, link, absTree) {
		t.Skip("当前平台/环境无法构造目录链接，跳过 partial_failure golden")
	}
}

// normalizeJSONSep 把 JSON 输出中的路径分隔符统一为 '/'：
// Windows 下 filepath 分隔符 '\' 在 JSON 中被转义为双反斜杠，先折叠双反斜杠再兜底单反斜杠。
func normalizeJSONSep(s string) string {
	s = strings.ReplaceAll(s, `\\`, "/")
	s = strings.ReplaceAll(s, `\`, "/")
	return s
}

// allocatedBytesRe 匹配 JSON 中的 allocated_bytes 整数字段。
// 簇大小/压缩随文件系统而变，golden 比对前一律折成 0（文档 §8.2）。
var allocatedBytesRe = regexp.MustCompile(`"allocated_bytes": \d+`)

func normalizeAllocatedBytes(s string) string {
	return allocatedBytesRe.ReplaceAllString(s, `"allocated_bytes": 0`)
}
