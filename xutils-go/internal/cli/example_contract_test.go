package cli

import (
	"bytes"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"reflect"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/core"
	"github.com/xutils/xutils-go/internal/output"
)

// findSamplesTree 从包目录（internal/cli）上溯定位仓库根的 samples/fixtures/tree（D6 示例即契约夹具）。
// 未生成时自建等价临时夹具，保证示例验收不因仓库夹具缺失而跳过。
func findSamplesTree(t *testing.T) string {
	t.Helper()
	cwd, err := os.Getwd()
	if err != nil {
		t.Fatalf("Getwd: %v", err)
	}
	// internal/cli → xutils-go → 仓库根。
	abs, err := filepath.Abs(filepath.Join(cwd, "..", "..", "..", "samples", "fixtures", "tree"))
	if err != nil {
		t.Fatalf("Abs: %v", err)
	}
	if fi, err := os.Stat(abs); err == nil && fi.IsDir() {
		return abs
	}
	fallback := buildTreeFixture(t)
	writeFileAbs(t, filepath.Join(fallback, "build", "generated"), 50)
	writeFileAbs(t, filepath.Join(fallback, "docs", "readme"), 60)
	return fallback
}

// TestExampleContract 验证 --help 的示例即契约：对真实 samples/fixtures/tree 跑真实命令行，
// 只断言**结构与退出码**，不写死精确字节总数（规避 Windows CRLF / Unix LF 行尾导致的夹具字节漂移）。
func TestExampleContract(t *testing.T) {
	tree := findSamplesTree(t)

	runArgs := func(args ...string) (string, int) {
		var out, errb bytes.Buffer
		// C3：调内部 run 并显式传 stderrIsTTY=false，避免交互式终端下进度写脏 buffer。
		exit := run(args, &out, &errb, false, false)
		return out.String(), exit
	}

	// 示例 1：人类可读默认 → 退出码 0；单行「size\ttree」，TAB 分隔，顶层行回显输入路径。
	t.Run("human_default", func(t *testing.T) {
		out, exit := runArgs(tree)
		if exit != 0 {
			t.Fatalf("退出码 = %d, 期望 0", exit)
		}
		lines := strings.Split(strings.TrimRight(out, "\n"), "\n")
		if len(lines) != 1 {
			t.Fatalf("应只有顶层 1 行，实际 %d 行：%q", len(lines), out)
		}
		if !strings.Contains(lines[0], "\t") {
			t.Errorf("人类轨应以 TAB 分隔：%q", lines[0])
		}
		if !strings.HasSuffix(lines[0], tree) {
			t.Errorf("顶层行应以输入路径结尾（逐字回显）：%q", lines[0])
		}
	})

	// 示例 2：--bytes → 退出码 0；size 段为整数。
	t.Run("bytes", func(t *testing.T) {
		out, exit := runArgs("--bytes", tree)
		if exit != 0 {
			t.Fatalf("退出码 = %d, 期望 0", exit)
		}
		f := strings.SplitN(strings.TrimRight(out, "\n"), "\t", 2)
		if len(f) != 2 {
			t.Fatalf("行格式异常：%q", out)
		}
		if _, err := strconv.ParseInt(f[0], 10, 64); err != nil {
			t.Errorf("--bytes 的 size 段应为整数：%q", f[0])
		}
	})

	// 示例 3：--max-depth 1 --sort → 退出码 0；首行为顶层，随后 children 按 bytes 降序。
	// 加 --bytes 便于数值断言（真实示例为人类可读，此处仅附加 --bytes 验证排序契约，不改结构）。
	t.Run("depth1_sort", func(t *testing.T) {
		out, exit := runArgs("--max-depth", "1", "--sort", "--bytes", tree)
		if exit != 0 {
			t.Fatalf("退出码 = %d, 期望 0", exit)
		}
		lines := strings.Split(strings.TrimRight(out, "\n"), "\n")
		if len(lines) < 2 {
			t.Fatalf("应含顶层行 + ≥1 子目录行，实际 %d 行：%q", len(lines), out)
		}
		if !strings.HasSuffix(lines[0], "\t"+tree) {
			t.Errorf("首行应为顶层路径：%q", lines[0])
		}
		var prev int64 = -1
		for i, ln := range lines[1:] {
			f := strings.SplitN(ln, "\t", 2)
			if len(f) != 2 {
				t.Fatalf("子行格式异常：%q", ln)
			}
			b, err := strconv.ParseInt(f[0], 10, 64)
			if err != nil {
				t.Fatalf("子行 size 非整数：%q", ln)
			}
			if prev >= 0 && b > prev {
				t.Errorf("children 未按 bytes 降序：第 %d 行 %d > 前一行 %d", i+2, b, prev)
			}
			prev = b
		}
	})

	// 示例 4：--json → 退出码 0；可解析，tool/version/command/ok/result.paths 齐备，bytes 为整数。
	t.Run("json", func(t *testing.T) {
		out, exit := runArgs("--json", tree)
		if exit != 0 {
			t.Fatalf("退出码 = %d, 期望 0", exit)
		}
		var env output.Envelope
		if err := json.Unmarshal([]byte(out), &env); err != nil {
			t.Fatalf("JSON 解析失败：%v", err)
		}
		if env.Tool != "sizex" || env.Version == "" || env.Command != "sizex" {
			t.Errorf("envelope 头部异常：tool=%q version=%q command=%q", env.Tool, env.Version, env.Command)
		}
		if !env.OK || env.Error != nil {
			t.Errorf("成功时 ok 应为 true、error 应为 null：ok=%v error=%+v", env.OK, env.Error)
		}
		if env.Result == nil || len(env.Result.Paths) != 1 {
			t.Fatalf("result.paths 应含 1 个元素，实际 %+v", env.Result)
		}
		if env.Result.Paths[0].Bytes <= 0 {
			t.Errorf("bytes 应为正整数，实际 %d", env.Result.Paths[0].Bytes)
		}
		if env.Result.Paths[0].Human == "" {
			t.Errorf("human 字段应非空（与人类轨同源）")
		}
		if env.Result.Paths[0].AllocatedBytes < 0 {
			t.Errorf("allocated_bytes 应 ≥ 0，实际 %d", env.Result.Paths[0].AllocatedBytes)
		}
		if env.Result.Paths[0].HardlinksDeduped != 0 {
			t.Errorf("无硬链接夹具 hardlinks_deduped 应为 0，实际 %d", env.Result.Paths[0].HardlinksDeduped)
		}
	})

	// 示例 5（--help 示例即契约，W11）：--exclude 多模式排除。
	// help.go 示例为 `sizex --exclude node_modules --exclude .git -d 1 .`；此处在 samples/fixtures/tree
	// 上跑等效命令（排除已存在的 build/docs 子目录），断言退出码 0 + 被排除项不出现在输出中。
	// （等效命令行亦在 exclude_test.go 覆盖；本处侧重示例契约的结构断言。）
	t.Run("exclude_multi", func(t *testing.T) {
		// 祖先目录也可含 build/docs，检查完整路径与精确汇总，避免误判。
		root := filepath.Join(t.TempDir(), "build-temp", "tree")
		writeFileAbs(t, filepath.Join(root, "build", "a"), 7)
		writeFileAbs(t, filepath.Join(root, "docs", "b"), 8)
		keep := filepath.Join(root, "keep")
		writeFileAbs(t, filepath.Join(keep, "c"), 9)
		out, exit := runArgs("--exclude", "build", "--exclude", "docs", "-d", "1", "--bytes", root)
		if exit != 0 || out != "9\t"+root+"\n9\t"+keep+"\n" {
			t.Fatalf("排除两个子目录后应只计 keep，退出码 %d，结果 %q", exit, out)
		}
	})

	// 示例 6（--help 示例即契约，W11）：-x/--one-file-system 不跨挂载点。
	// help.go 示例为 `sizex -x -d 2 /home`；此处在单设备的 samples/fixtures/tree 上跑等效命令，
	// 断言退出码 0、结构与不带 -x 一致（单设备上 -x 不影响结果）。
	// （等效命令行亦在 onefs_test.go 覆盖；本处侧重示例契约的结构断言。）
	t.Run("one_file_system", func(t *testing.T) {
		outX, exitX := runArgs("-x", "-d", "2", tree)
		if exitX != 0 {
			t.Fatalf("-x 退出码 = %d, 期望 0", exitX)
		}
		outPlain, exitPlain := runArgs("-d", "2", tree)
		if exitPlain != 0 {
			t.Fatalf("不带 -x 退出码 = %d, 期望 0", exitPlain)
		}
		if outX != outPlain {
			t.Errorf("单设备上 -x 应不影响结果：\n带 -x=%q\n不带=%q", outX, outPlain)
		}
	})

	// 示例 7（v0.3，--help 示例即契约）：--allocated --bytes 打印占用整数。
	t.Run("allocated_bytes", func(t *testing.T) {
		out, exit := runArgs("--allocated", "--bytes", tree)
		if exit != 0 {
			t.Fatalf("退出码 = %d, 期望 0", exit)
		}
		f := strings.SplitN(strings.TrimRight(out, "\n"), "\t", 2)
		if len(f) != 2 {
			t.Fatalf("行格式异常：%q", out)
		}
		n, err := strconv.ParseInt(f[0], 10, 64)
		if err != nil {
			t.Errorf("--allocated --bytes 的 size 段应为整数：%q", f[0])
		}
		if n < 0 {
			t.Errorf("allocated 不应为负：%d", n)
		}
		if !strings.HasSuffix(f[1], filepath.Base(tree)) && f[1] != tree {
			t.Errorf("路径应回显输入：%q", f[1])
		}
	})

	// 示例 8（v0.4，--help 示例即契约）：--dedupe-hardlinks --bytes 仍打印整数总字节。
	t.Run("dedupe_hardlinks_bytes", func(t *testing.T) {
		out, exit := runArgs("--dedupe-hardlinks", "--bytes", tree)
		if exit != 0 {
			t.Fatalf("退出码 = %d, 期望 0", exit)
		}
		f := strings.SplitN(strings.TrimRight(out, "\n"), "\t", 2)
		if len(f) != 2 {
			t.Fatalf("行格式异常：%q", out)
		}
		if _, err := strconv.ParseInt(f[0], 10, 64); err != nil {
			t.Errorf("--dedupe-hardlinks --bytes 的 size 段应为整数：%q", f[0])
		}
		plain, _ := runArgs("--bytes", tree)
		if out != plain {
			t.Errorf("无硬链接夹具上 --dedupe-hardlinks 应与缺省体积相同：\n去重=%q\n缺省=%q", out, plain)
		}
	})

	// 示例 9（v0.5，--help 示例即契约）：echo path | sizex - 合成一份人类轨汇总。
	t.Run("stdin_dash", func(t *testing.T) {
		var out, errb bytes.Buffer
		exit := runWith([]string{"-"}, &out, &errb, strings.NewReader(tree+"\n"), false, false)
		if exit != 0 {
			t.Fatalf("退出码 = %d, 期望 0；stderr=%q", exit, errb.String())
		}
		lines := strings.Split(strings.TrimRight(out.String(), "\n"), "\n")
		if len(lines) != 1 {
			t.Fatalf("应只有顶层 1 行，实际 %d 行：%q", len(lines), out.String())
		}
		if !strings.Contains(lines[0], "\t") {
			t.Errorf("人类轨应以 TAB 分隔：%q", lines[0])
		}
		if !strings.HasSuffix(lines[0], tree) {
			t.Errorf("顶层行应以 stdin 路径原文结尾：%q", lines[0])
		}
		// --json 仍单个 envelope，paths 长度 1。
		var jout, jerr bytes.Buffer
		jexit := runWith([]string{"--json", "-"}, &jout, &jerr, strings.NewReader(tree+"\n"), false, false)
		if jexit != 0 {
			t.Fatalf("--json - 退出码 = %d", jexit)
		}
		var env output.Envelope
		if err := json.Unmarshal(jout.Bytes(), &env); err != nil {
			t.Fatalf("JSON 解析失败：%v", err)
		}
		if env.Version != "0.9.4" || env.Result == nil || len(env.Result.Paths) != 1 {
			t.Errorf("单个 envelope paths 应对应一行输入：version=%q paths=%+v", env.Version, env.Result)
		}
	})

	// 示例 10（v0.6，--help 示例即契约）：--jobs 4 顶层汇总与 --jobs 1 一致。
	t.Run("jobs_parallel", func(t *testing.T) {
		out4, exit4 := runArgs("--jobs", "4", tree)
		if exit4 != 0 {
			t.Fatalf("--jobs 4 退出码 = %d, 期望 0", exit4)
		}
		out1, exit1 := runArgs("--jobs", "1", tree)
		if exit1 != 0 {
			t.Fatalf("--jobs 1 退出码 = %d, 期望 0", exit1)
		}
		if out4 != out1 {
			t.Errorf("--jobs 4 人类轨应与 --jobs 1 一致：\n4=%q\n1=%q", out4, out1)
		}
		j4, jexit4 := runArgs("--json", "--jobs", "4", tree)
		j1, jexit1 := runArgs("--json", "--jobs", "1", tree)
		if jexit4 != 0 || jexit1 != 0 {
			t.Fatalf("JSON 退出码 jobs4=%d jobs1=%d", jexit4, jexit1)
		}
		if j4 != j1 {
			t.Errorf("同一夹具 --jobs 1 与 --jobs 4 的 JSON 应相等")
		}
	})

	// 示例 11（v0.7，--help 示例即契约）：printf 'path\0' | sizex --read0 -。
	// 测试直接喂入 NUL 字节，不依赖 printf / find -print0。
	t.Run("read0_nul", func(t *testing.T) {
		payload := tree + "\x00"
		var out, errb bytes.Buffer
		exit := runWith([]string{"--read0", "-"}, &out, &errb, strings.NewReader(payload), false, false)
		if exit != 0 {
			t.Fatalf("退出码 = %d, 期望 0；stderr=%q", exit, errb.String())
		}
		lines := strings.Split(strings.TrimRight(out.String(), "\n"), "\n")
		if len(lines) != 1 || !strings.Contains(lines[0], "\t") || !strings.HasSuffix(lines[0], tree) {
			t.Fatalf("人类轨应为一行 TAB 分隔并以路径结尾：%q", out.String())
		}
		var jout, jerr bytes.Buffer
		jexit := runWith([]string{"--json", "--read0", "-"}, &jout, &jerr, strings.NewReader(payload), false, false)
		if jexit != 0 {
			t.Fatalf("--json --read0 退出码 = %d；stderr=%q", jexit, jerr.String())
		}
		var env output.Envelope
		if err := json.Unmarshal(jout.Bytes(), &env); err != nil {
			t.Fatalf("JSON 解析失败：%v", err)
		}
		if env.Version != "0.9.4" || env.Result == nil || len(env.Result.Paths) != 1 || env.Result.Paths[0].Path != tree {
			t.Errorf("单个 envelope 应对应一条 NUL 记录：version=%q paths=%+v", env.Version, env.Result)
		}
	})
}

func TestRootHelp_GroupsAndDefaults(t *testing.T) {
	help, stderr, code := runCLI(t, "--help")
	if code != 0 || stderr != "" {
		t.Fatalf("帮助退出码=%d stderr=%q", code, stderr)
	}
	sections := []struct{ title, flags string }{
		{"查看目录大小", "max-depth sort bytes"},
		{"找最大文件", "top-files top-by"},
		{"需要时调整统计方式", "allocated disk-usage dedupe-hardlinks exclude one-file-system follow no-follow max-visited jobs"},
		{"输入与输出", "read0 json quiet verbose no-color no-progress"},
		{"帮助与版本", "help version completion"},
	}
	row := regexp.MustCompile(`^\s+(?:-[A-Za-z],\s+)?--([a-z0-9-]+)\b`)
	got := map[string][]string{}
	group := ""
	optionsText := help[strings.Index(help, "查看目录大小选项："):strings.Index(help, "统计口径与详细参考：")]
	for _, line := range strings.Split(optionsText, "\n") {
		if strings.HasSuffix(line, "选项：") {
			group = strings.TrimSuffix(line, "选项：")
		}
		if m := row.FindStringSubmatch(line); m != nil {
			got[group] = append(got[group], m[1])
		}
	}
	if len(got) != len(sections) {
		t.Fatalf("选项分组=%+v", got)
	}
	last := strings.Index(help, "常用任务示例：")
	for _, section := range sections {
		if !reflect.DeepEqual(got[section.title], strings.Fields(section.flags)) {
			t.Errorf("%s 的选项缺失、重复或顺序错误：%v", section.title, got[section.title])
		}
		pos := strings.Index(help, section.title+"选项：")
		if pos <= last {
			t.Errorf("常用示例与分组层次错误：%s", section.title)
		}
		last = pos
	}
	for _, shorthand := range []string{"-d, --max-depth", "-s, --sort", "-b, --bytes", "-x, --one-file-system", "-L, --follow", "-q, --quiet", "-v, --verbose", "-h, --help", "-V, --version"} {
		if strings.Count(help, shorthand) != 1 {
			t.Errorf("短名缺失或重复：%s", shorthand)
		}
	}
	if strings.Count(help, `(default "bytes")`) != 1 || strings.Count(help, "(default 1)") != 1 {
		t.Error("非零默认值未从实际参数定义展示")
	}
	var out, errb bytes.Buffer
	opts, paths, exit, handled := parse(nil, &out, &errb)
	if len(opts.Exclude) != 0 {
		t.Fatal("默认排除模式改变")
	}
	opts.Exclude = nil
	if exit != 0 || handled || !reflect.DeepEqual(opts, Options{Jobs: 1, TopBy: "bytes"}) || !reflect.DeepEqual(paths, []string{"."}) {
		t.Fatalf("默认选项/路径改变：%+v paths=%v exit=%d handled=%v", opts, paths, exit, handled)
	}
}

func TestRootHelp_TaskExamples(t *testing.T) {
	root := buildTreeFixture(t)
	writeFileAbs(t, filepath.Join(root, "build", "generated.bin"), 100)
	writeFileAbs(t, filepath.Join(root, "zero.bin"), 0)
	t.Chdir(root)
	base, stderr, code := runTopJSON(t, "", ".")
	if code != 0 || stderr != "" || base.Result == nil || len(base.Result.Paths) != 1 {
		t.Fatalf("基准汇总：code=%d stderr=%q env=%+v", code, stderr, base)
	}
	r := base.Result.Paths[0]
	if r.Bytes != 4700 || r.Files != 7 || r.Dirs != 6 || r.Human != "4.6 KiB" || r.TopFiles != nil {
		t.Fatalf("自建目录实际汇总错误：%+v", r)
	}
	files := []struct {
		path  string
		bytes int64
	}{
		{"other/e.txt", 2000}, {"sub/deep/d.txt", 800}, {"sub/c.txt", 700},
		{"b.txt", 600}, {"a.txt", 500}, {"build/generated.bin", 100}, {"zero.bin", 0},
	}
	entries := make([]core.FileEntry, 0, len(files))
	var allocated int64
	for _, file := range files {
		env, errout, exit := runTopJSON(t, "", filepath.FromSlash(file.path))
		if exit != 0 || errout != "" || env.Result == nil || len(env.Result.Paths) != 1 {
			t.Fatalf("普通文件实际统计失败：%s", file.path)
		}
		f := env.Result.Paths[0]
		if f.Type != "file" || f.Bytes != file.bytes || f.AllocatedBytes < 0 {
			t.Fatalf("普通文件字段：%+v", f)
		}
		allocated += f.AllocatedBytes
		entries = append(entries, core.FileEntry{Path: filepath.FromSlash(file.path), Bytes: file.bytes, AllocatedBytes: f.AllocatedBytes})
	}
	if r.AllocatedBytes != allocated {
		t.Fatalf("占用汇总=%d，实际普通文件合计=%d", r.AllocatedBytes, allocated)
	}
	for _, tc := range []struct {
		name  string
		args  []string
		human string
	}{
		{"directory", []string{"."}, "4.6 KiB\t.\n"},
		{"directory_sorted", []string{"--max-depth", "1", "--sort", "."}, "4.6 KiB\t.\n2.0 KiB\tother\n1.5 KiB\tsub\n100 B\tbuild\n0 B\tempty\n"},
		{"largest_files", []string{"--top-files", "10", "."}, ""},
		{"allocated", []string{"--allocated", "--bytes", "."}, fmt.Sprintf("%d\t.\n", allocated)},
		{"exclude", []string{"--exclude", "build", "."}, "4.5 KiB\t.\n"},
		{"allocated_ranking_json", []string{"--top-files", "5", "--top-by", "allocated", "--json", "."}, ""},
	} {
		t.Run(tc.name, func(t *testing.T) {
			stdout, errout, exit := runCLI(t, tc.args...)
			if exit != 0 || errout != "" {
				t.Fatalf("根帮助命令失败：%v exit=%d stderr=%q", tc.args, exit, errout)
			}
			if tc.human != "" && stdout != tc.human {
				t.Fatalf("实际任务输出=%q want=%q", stdout, tc.human)
			}
			env, errout, exit := runTopJSON(t, "", tc.args...)
			if exit != 0 || errout != "" || env.Result == nil || len(env.Result.Paths) != 1 {
				t.Fatalf("同任务 JSON 失败：%+v stderr=%q exit=%d", env, errout, exit)
			}
			report := env.Result.Paths[0]
			if tc.name == "exclude" {
				if report.Bytes != 4600 || report.Files != 6 || report.Dirs != 5 {
					t.Fatalf("排除目录的实际汇总：%+v", report)
				}
			} else if report.Bytes != r.Bytes || report.Files != r.Files || report.Dirs != r.Dirs || report.AllocatedBytes != allocated {
				t.Fatalf("任务改变统计口径：%+v", report)
			}
			if tc.name == "directory_sorted" {
				want := []struct {
					path  string
					bytes int64
				}{{"other", 2000}, {"sub", 1500}, {"build", 100}, {"empty", 0}}
				if len(report.Children) != len(want) {
					t.Fatalf("目录小计：%+v", report.Children)
				}
				for i, child := range report.Children {
					if normalizeSep(child.Path) != want[i].path || child.Bytes != want[i].bytes {
						t.Fatalf("目录排序：%+v", child)
					}
				}
			}
			if tc.name == "largest_files" {
				if len(report.Children) != 0 || report.TopFiles == nil || report.TopFiles.Limit != 10 || report.TopFiles.RankBy != "bytes" || !reflect.DeepEqual(report.TopFiles.Entries, entries) {
					t.Fatalf("最大普通文件与深度边界：%+v", report.TopFiles)
				}
				want := "4.6 KiB\t.\n文件榜单（排序指标：bytes，最多 10 项）\nbytes\tallocated_bytes\tpath\n"
				for _, entry := range entries {
					want += fmt.Sprintf("%s\t%s\t%s\n", core.FormatBytes(entry.Bytes), core.FormatBytes(entry.AllocatedBytes), normalizeSep(entry.Path))
				}
				if stdout != want {
					t.Fatalf("榜单双轨不同源：%q want=%q", stdout, want)
				}
			}
			if tc.name == "allocated_ranking_json" {
				want := append([]core.FileEntry(nil), entries...)
				sort.Slice(want, func(i, j int) bool {
					if want[i].AllocatedBytes != want[j].AllocatedBytes {
						return want[i].AllocatedBytes > want[j].AllocatedBytes
					}
					return normalizeSep(want[i].Path) < normalizeSep(want[j].Path)
				})
				if report.TopFiles == nil || report.TopFiles.Limit != 5 || report.TopFiles.RankBy != "allocated" || !reflect.DeepEqual(report.TopFiles.Entries, want[:5]) {
					t.Fatalf("实际占用排序及双指标字段：%+v want=%+v", report.TopFiles, want[:5])
				}
			}
		})
	}
}
