package cli

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/recentx/core"
	"github.com/xutils/xutils-go/internal/recentx/output"
)

func writeAged(t *testing.T, path string, mtime time.Time) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, []byte("x"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.Chtimes(path, mtime, mtime); err != nil {
		t.Fatal(err)
	}
	info, err := os.Lstat(path)
	if err != nil {
		t.Fatal(err)
	}
	delta := info.ModTime().Sub(mtime)
	if delta < 0 {
		delta = -delta
	}
	if delta > 2*time.Second {
		t.Fatalf("mtime 未落下 %s：请求 %s 读回 %s", path, mtime.Format(time.RFC3339Nano), info.ModTime().UTC().Format(time.RFC3339Nano))
	}
}

func decodeEnv(t *testing.T, out string) output.Envelope {
	t.Helper()
	var env output.Envelope
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	return env
}

func resultKeys(t *testing.T, out string) (result map[string]any, groups []map[string]any) {
	t.Helper()
	var env map[string]any
	if err := json.Unmarshal([]byte(out), &env); err != nil {
		t.Fatal(err)
	}
	raw, ok := env["result"].(map[string]any)
	if !ok || raw == nil {
		t.Fatalf("result 缺失：%s", out)
	}
	switch gs := raw["groups"].(type) {
	case nil:
		return raw, nil
	case []any:
		for _, g := range gs {
			gm, ok := g.(map[string]any)
			if !ok {
				t.Fatalf("组不是对象：%v", g)
			}
			groups = append(groups, gm)
		}
		return raw, groups
	default:
		t.Fatalf("groups 类型异常：%T", raw["groups"])
	}
	return raw, groups
}

func TestGroupByContract(t *testing.T) {
	root := t.TempDir()
	now := time.Now().UTC().Truncate(time.Second)
	rels := []struct {
		rel string
		age time.Duration
	}{
		{filepath.Join("dirA", "note.txt"), 0},
		{filepath.Join("dirB", "note.txt"), 5 * time.Second},
		{filepath.Join("dirA", "Readme.MD"), 10 * time.Second},
		{filepath.Join("dirC", "a.tar.gz"), 15 * time.Second},
		{filepath.Join("dirC", ".gitignore"), 20 * time.Second},
		{filepath.Join("dirB", "noext"), 25 * time.Second},
		{filepath.Join("dirB", "File.TXT"), 30 * time.Second},
	}
	for _, it := range rels {
		writeAged(t, filepath.Join(root, it.rel), now.Add(-it.age))
	}
	// 末尾点文件名在 Windows 上可能被系统剥掉，规则由 ExtensionKey 纯函数覆盖。

	legacyHuman, errb, exit := runCLI("--group", root)
	if exit != 0 {
		t.Fatalf("legacy human exit=%d err=%q", exit, errb)
	}
	dirHuman, errb, exit := runCLI("--group-by", "directory", root)
	if exit != 0 {
		t.Fatalf("directory human exit=%d err=%q", exit, errb)
	}
	if dirHuman != legacyHuman {
		t.Fatalf("显式 directory 人类轨应与 --group 相同：\n%s\nvs\n%s", dirHuman, legacyHuman)
	}
	if strings.Contains(legacyHuman, "(no extension)") || strings.Contains(legacyHuman, "\n.txt\n") {
		t.Fatalf("目录组标题不应是扩展名：%q", legacyHuman)
	}
	for _, line := range strings.Split(legacyHuman, "\n") {
		if !strings.Contains(line, "\t") {
			continue
		}
		parts := strings.SplitN(line, "\t", 2)
		if strings.ContainsAny(parts[1], `/\`) {
			t.Fatalf("目录组文件行应是基名：%q", line)
		}
	}

	legacyJSON, errb, exit := runCLI("--json", "--group", root)
	if exit != 0 {
		t.Fatalf("legacy json exit=%d err=%q out=%s", exit, errb, legacyJSON)
	}
	rawResult, rawGroups := resultKeys(t, legacyJSON)
	if _, ok := rawResult["group_by"]; ok {
		t.Fatalf("单独 --group 不得出现 group_by：%s", legacyJSON)
	}
	if len(rawGroups) != 3 {
		t.Fatalf("应有 dirA/dirB/dirC 三组：%s", legacyJSON)
	}
	for _, g := range rawGroups {
		if _, ok := g["extension"]; ok {
			t.Fatalf("旧目录组不得含 extension：%v", g)
		}
		if _, ok := g["dir"]; !ok {
			t.Fatalf("旧目录组应含 dir：%v", g)
		}
	}
	env := decodeEnv(t, legacyJSON)
	if !env.Result.Group || env.Result.GroupBy != "" || filepath.Base(env.Result.Groups[0].Dir) != "dirA" {
		t.Fatalf("首组应为 dirA：%+v", env.Result)
	}

	dirJSON, errb, exit := runCLI("--json", "--group-by", "directory", root)
	if exit != 0 {
		t.Fatalf("directory json exit=%d err=%q", exit, errb)
	}
	const marker = "\n    \"group_by\": \"directory\","
	if strings.Replace(dirJSON, marker, "", 1) != legacyJSON {
		t.Fatalf("显式 directory 的 JSON 除 group_by 外应与 --group 相同")
	}

	extJSON, errb, exit := runCLI("--json", "--group-by", "extension", root)
	if exit != 0 {
		t.Fatalf("extension json exit=%d err=%q out=%s", exit, errb, extJSON)
	}
	env = decodeEnv(t, extJSON)
	if env.Result == nil || env.Result.GroupBy != core.GroupByExtension || env.Result.Count != len(rels) {
		t.Fatalf("extension 结果：%+v", env.Result)
	}
	wantOrder := []string{".txt", ".md", ".gz", ""}
	if len(env.Result.Groups) != len(wantOrder) {
		t.Fatalf("首现组序应为 %v，得到 %+v", wantOrder, env.Result.Groups)
	}
	flat := 0
	var txtPaths []string
	for i, g := range env.Result.Groups {
		if g.Dir != "" || g.Extension == nil || *g.Extension != wantOrder[i] {
			t.Fatalf("第 %d 组键：dir=%q ext=%v", i, g.Dir, g.Extension)
		}
		if g.Count != len(g.Files) {
			t.Fatalf("组 count：%+v", g)
		}
		flat += g.Count
		if *g.Extension == ".txt" {
			for _, f := range g.Files {
				txtPaths = append(txtPaths, f.Path)
			}
		}
		if *g.Extension == ".tar.gz" {
			t.Fatal("多重后缀不得得到 .tar.gz")
		}
	}
	if flat != env.Result.Count {
		t.Fatalf("groups 应划分 files：flat=%d count=%d", flat, env.Result.Count)
	}
	wantFiles := []string{
		filepath.Join("dirA", "note.txt"),
		filepath.Join("dirB", "note.txt"),
		filepath.Join("dirA", "Readme.MD"),
		filepath.Join("dirC", "a.tar.gz"),
		filepath.Join("dirC", ".gitignore"),
		filepath.Join("dirB", "noext"),
		filepath.Join("dirB", "File.TXT"),
	}
	if len(env.Result.Files) != len(wantFiles) {
		t.Fatalf("files 数量：%+v", env.Result.Files)
	}
	for i, f := range env.Result.Files {
		if !strings.HasSuffix(f.Path, wantFiles[i]) {
			t.Fatalf("全集顺序在 %d 处应为 %s，得到 %s", i, wantFiles[i], f.Path)
		}
	}
	// 组是全集的划分：同一路径只出现一次，组内相对顺序与全集一致。
	pos := map[string]int{}
	for i, f := range env.Result.Files {
		pos[f.Path] = i
	}
	seenPath := map[string]bool{}
	for _, g := range env.Result.Groups {
		prev := -1
		for _, gf := range g.Files {
			if seenPath[gf.Path] {
				t.Fatalf("路径重复出现：%s", gf.Path)
			}
			seenPath[gf.Path] = true
			if pos[gf.Path] < prev {
				t.Fatalf("组内顺序偏离全集：%s", gf.Path)
			}
			prev = pos[gf.Path]
		}
	}
	if len(seenPath) != len(env.Result.Files) {
		t.Fatalf("分组后路径数 %d != files %d", len(seenPath), len(env.Result.Files))
	}
	if len(txtPaths) != 3 {
		t.Fatalf(".txt 应含两份 note.txt 与 File.TXT：%v", txtPaths)
	}
	if !strings.Contains(txtPaths[0], "dirA") || !strings.Contains(txtPaths[1], "dirB") || filepath.Base(txtPaths[2]) != "File.TXT" {
		t.Fatalf("大写后缀与跨目录同名应留在同一 .txt 组并保持原序：%v", txtPaths)
	}
	none := env.Result.Groups[3]
	var noneNames []string
	for _, f := range none.Files {
		noneNames = append(noneNames, filepath.Base(f.Path))
	}
	if strings.Join(noneNames, ",") != ".gitignore,noext" {
		t.Fatalf("点文件与无点文件应归无扩展组：%v", noneNames)
	}

	extHuman, errb, exit := runCLI("--group-by", "extension", root)
	if exit != 0 {
		t.Fatalf("extension human exit=%d err=%q", exit, errb)
	}
	wantHuman := output.FormatResult(env.Result, false)
	if strings.TrimSuffix(extHuman, "\n") != wantHuman {
		t.Fatalf("人类轨应与 JSON 同源：\nhuman=%q\nmodel=%q", extHuman, wantHuman)
	}
	if !strings.Contains(extHuman, "(no extension)") || !strings.Contains(extHuman, "\n.txt\n") && !strings.HasPrefix(extHuman, ".txt\n") {
		t.Fatalf("扩展名标题应为 .txt 与 (no extension)：%q", extHuman)
	}
	for _, p := range txtPaths[:2] {
		if !strings.Contains(extHuman, p) {
			t.Fatalf("跨目录同名应显示完整路径 %s：%q", p, extHuman)
		}
	}

	quiet, errb, exit := runCLI("-q", "--group-by", "extension", root)
	if exit != 0 {
		t.Fatalf("quiet exit=%d err=%q", exit, errb)
	}
	if strings.Contains(quiet, "\t") || !strings.Contains(quiet, "(no extension)") || !strings.Contains(quiet, txtPaths[0]) {
		t.Fatalf("quiet 应保留组标题和完整路径：%q", quiet)
	}

	topJSON, errb, exit := runCLI("--json", "--group-by", "extension", "--top", "3", root)
	if exit != 0 {
		t.Fatalf("top exit=%d err=%q", exit, errb)
	}
	top := decodeEnv(t, topJSON)
	plain, errb, exit := runCLI("--json", "--top", "3", root)
	if exit != 0 {
		t.Fatalf("plain top exit=%d err=%q", exit, errb)
	}
	plainEnv := decodeEnv(t, plain)
	if top.Result.Count != 3 || len(top.Result.Groups) != 2 || top.Result.Groups[0].Count != 2 || top.Result.Groups[1].Count != 1 {
		t.Fatalf("全局 top=3 应只留 .txt 两条和 .md 一条：%+v", top.Result)
	}
	if *top.Result.Groups[0].Extension != ".txt" || *top.Result.Groups[1].Extension != ".md" {
		t.Fatalf("top 后首现顺序错：%+v", top.Result.Groups)
	}
	if len(plainEnv.Result.Files) != len(top.Result.Files) {
		t.Fatalf("分组不得改变 top 选出的集合")
	}
	for i := range plainEnv.Result.Files {
		if plainEnv.Result.Files[i].Path != top.Result.Files[i].Path {
			t.Fatalf("top 文件集应与未分组相同：plain=%+v grouped=%+v", plainEnv.Result.Files, top.Result.Files)
		}
	}

	exJSON, errb, exit := runCLI("--json", "--exclude", "dirC", "--group-by", "extension", root)
	if exit != 0 {
		t.Fatalf("exclude exit=%d err=%q", exit, errb)
	}
	ex := decodeEnv(t, exJSON)
	for _, g := range ex.Result.Groups {
		if g.Extension != nil && *g.Extension == ".gz" {
			t.Fatalf("exclude dirC 应先于分组去掉 .gz：%+v", ex.Result.Groups)
		}
		if g.Extension != nil && *g.Extension == "" {
			for _, f := range g.Files {
				if filepath.Base(f.Path) == ".gitignore" {
					t.Fatalf("exclude dirC 应先于分组去掉 .gitignore：%+v", ex.Result.Groups)
				}
			}
		}
	}
	if ex.Result.Count != 5 {
		t.Fatalf("exclude dirC 应剩 5 个文件：%+v", ex.Result)
	}

	depthJSON, errb, exit := runCLI("--json", "--max-depth", "0", "--group-by", "extension", root)
	if exit != 0 {
		t.Fatalf("max-depth exit=%d err=%q", exit, errb)
	}
	depth := decodeEnv(t, depthJSON)
	if depth.Result.Count != 0 || len(depth.Result.Groups) != 0 || depth.Result.GroupBy != core.GroupByExtension {
		t.Fatalf("max-depth 0 应先滤空再分组：%+v", depth.Result)
	}
}

func TestGroupByEmptyConflictAndInvalid(t *testing.T) {
	root := t.TempDir()
	p := filepath.Join(root, "old.txt")
	if err := os.WriteFile(p, []byte("o"), 0o644); err != nil {
		t.Fatal(err)
	}
	old := time.Now().Add(-3 * time.Hour).UTC().Truncate(time.Second)
	if err := os.Chtimes(p, old, old); err != nil {
		t.Fatal(err)
	}
	info, err := os.Lstat(p)
	if err != nil {
		t.Fatal(err)
	}
	if time.Since(info.ModTime()) < time.Hour {
		t.Skip("无法把 mtime 设到一小时前")
	}

	out, errb, exit := runCLI("--json", "--group-by", "extension", "--within", "1s", root)
	if exit != 0 {
		t.Fatalf("空结果 exit=%d err=%s out=%s", exit, errb, out)
	}
	env := decodeEnv(t, out)
	if !env.OK || env.Result == nil || env.Result.Count != 0 || env.Result.GroupBy != core.GroupByExtension || len(env.Result.Groups) != 0 {
		t.Fatalf("空结果应 groups=[] 且 group_by=extension：%+v", env.Result)
	}
	if !strings.Contains(out, `"groups": []`) || strings.Contains(out, `"extension": null`) {
		t.Fatalf("空扩展分组 JSON：%s", out)
	}
	human, errb, exit := runCLI("--group-by", "extension", "--within", "1s", root)
	if exit != 0 || strings.TrimSpace(human) != "" {
		t.Fatalf("空结果人类轨应为空，exit=%d err=%s out=%q", exit, errb, human)
	}

	out, _, exit = runCLI("--json", "--group=false", "--group-by", "extension", root)
	if exit != core.ExitUsage {
		t.Fatalf("冲突 exit=%d out=%s", exit, out)
	}
	env = decodeEnv(t, out)
	if env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeUsageError {
		t.Fatalf("冲突应为 usage_error：%+v", env)
	}
	out, _, exit = runCLI("--json", "--group-by", "directory", "--group=false", root)
	if exit != core.ExitUsage {
		t.Fatalf("反向冲突 exit=%d out=%s", exit, out)
	}

	out, _, exit = runCLI("--json", "--group", "--group-by", "extension", root)
	if exit != 0 {
		t.Fatalf("--group 与 --group-by extension 不冲突，exit=%d out=%s", exit, out)
	}
	env = decodeEnv(t, out)
	if env.Result == nil || env.Result.GroupBy != core.GroupByExtension {
		t.Fatalf("显式 group-by 应覆盖键：%+v", env.Result)
	}

	for _, bad := range []string{"nope", "EXTENSION", "ext", ""} {
		out, _, exit = runCLI("--json", "--group-by", bad, root)
		if exit != core.ExitInvalidInput {
			t.Fatalf("--group-by %q exit=%d out=%s", bad, exit, out)
		}
		env = decodeEnv(t, out)
		if env.OK || env.Error == nil || env.Error.Code != core.CodeInvalidGroupBy {
			t.Fatalf("--group-by %q 应为 invalid_group_by：%+v", bad, env)
		}
	}

	_, _, exit = runCLI("--group-by")
	if exit != core.ExitUsage {
		t.Fatalf("--group-by 缺值应退出 2，得到 %d", exit)
	}

	out, _, exit = runCLI("--json", "--group=false", root)
	if exit != 0 {
		t.Fatalf("--group=false exit=%d out=%s", exit, out)
	}
	env = decodeEnv(t, out)
	if env.Result == nil || env.Result.Group || env.Result.Groups != nil || env.Result.GroupBy != "" {
		t.Fatalf("--group=false 应不分组：%+v", env.Result)
	}
}
