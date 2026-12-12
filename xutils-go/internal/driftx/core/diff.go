package core

import "slices"

// DiffDocuments 比较两份已加载文档（纯函数：不计 captured_at / hostname）。
func DiffDocuments(leftPath, rightPath string, left, right *Document) *DiffReport {
	return DiffDocumentsWithScope(leftPath, rightPath, left, right, AllScope())
}

// DiffDocumentsWithScope 只比较 --scope 选中类；os/arch 始终计入。
func DiffDocumentsWithScope(leftPath, rightPath string, left, right *Document, scope Scope) *DiffReport {
	return CompareDocuments(leftPath, rightPath, left, right, scope, false, false)
}

// CompareDocuments 的原生模式保留 PATH 条目的有效空白。
func CompareDocuments(leftPath, rightPath string, left, right *Document, scope Scope, native, stateOnly bool) *DiffReport {
	if left.Path == nil {
		left.Path = []string{}
	}
	if right.Path == nil {
		right.Path = []string{}
	}
	rep := &DiffReport{
		Left:        leftPath,
		Right:       rightPath,
		Scope:       scope.Names(),
		OSChanged:   left.OS != right.OS,
		ArchChanged: left.Arch != right.Arch,
		Path:        PathDiff{Equal: true, Removed: []string{}, Added: []string{}},
		Tools:       []FieldChange{},
		Env:         []FieldChange{},
	}
	if scope.Path {
		rep.Path = diffPath(left.Path, right.Path, osIsWindows(left.OS), osIsWindows(right.OS), native)
	}
	if scope.Tools {
		rep.Tools = diffTools(left.Tools, right.Tools, osIsWindows(left.OS), osIsWindows(right.OS))
		if rep.Tools == nil {
			rep.Tools = []FieldChange{}
		}
	}
	if scope.Env {
		if stateOnly || left.Schema == StateSchema || right.Schema == StateSchema {
			rep.EnvComparison = "state_only"
			rep.Env = diffEnv(left.stateRecords(), right.stateRecords())
		} else {
			rep.Env = diffEnv(left.Env, right.Env)
		}
		if rep.Env == nil {
			rep.Env = []FieldChange{}
		}
	}
	if left.Schema == StateSchema || right.Schema == StateSchema || rep.EnvComparison != "" {
		rep.compareCoverage(left, right)
	}
	rep.Identical = len(rep.ScopeMismatch) == 0 && !rep.OSChanged && !rep.ArchChanged && rep.Path.Equal && len(rep.Tools) == 0 && len(rep.Env) == 0
	return rep
}

func diffPath(left, right []string, winL, winR, native bool) PathDiff {
	ln := make([]string, len(left))
	rn := make([]string, len(right))
	for i, p := range left {
		ln[i] = normalizePathEntry(p, winL, native)
	}
	for i, p := range right {
		rn[i] = normalizePathEntry(p, winR, native)
	}
	d := PathDiff{
		Equal:   slices.Equal(ln, rn),
		Removed: []string{},
		Added:   []string{},
	}
	if d.Equal {
		return d
	}
	lCount := countNorm(ln)
	rCount := countNorm(rn)
	d.Reordered = sameCounts(lCount, rCount)
	if d.Reordered {
		return d
	}
	// 按原文列出多出来的条目（消耗规范化计数）。
	for i, n := range ln {
		if rCount[n] > 0 {
			rCount[n]--
			continue
		}
		d.Removed = append(d.Removed, left[i])
	}
	lAvail := countNorm(ln)
	for i, n := range rn {
		if lAvail[n] > 0 {
			lAvail[n]--
			continue
		}
		d.Added = append(d.Added, right[i])
	}
	return d
}

func countNorm(ns []string) map[string]int {
	m := make(map[string]int, len(ns))
	for _, n := range ns {
		m[n]++
	}
	return m
}

func sameCounts(a, b map[string]int) bool {
	if len(a) != len(b) {
		return false
	}
	for k, v := range a {
		if b[k] != v {
			return false
		}
	}
	return true
}

func diffTools(left, right []ToolEntry, winL, winR bool) []FieldChange {
	lm := indexTools(left)
	rm := indexTools(right)
	names := orderedUnion(toolNames(left), toolNames(right), ToolCatalog)
	out := make([]FieldChange, 0)
	for _, name := range names {
		l, lok := lm[name]
		r, rok := rm[name]
		lFound := lok && l.Found
		rFound := rok && r.Found
		switch {
		case !lFound && !rFound:
			continue
		case lFound && !rFound:
			out = append(out, FieldChange{Name: name, Change: ChangeOnlyLeft, Left: l.Path, Right: nil})
		case !lFound && rFound:
			out = append(out, FieldChange{Name: name, Change: ChangeOnlyRight, Left: nil, Right: r.Path})
		default:
			lp := deref(l.Path)
			rp := deref(r.Path)
			pathEq := NormalizePathEntry(lp, winL) == NormalizePathEntry(rp, winR)
			verEq := deref(l.Version) == deref(r.Version)
			if pathEq && verEq {
				continue
			}
			if pathEq {
				out = append(out, FieldChange{Name: name, Change: ChangeChanged, Left: l.Version, Right: r.Version})
				continue
			}
			out = append(out, FieldChange{Name: name, Change: ChangeChanged, Left: l.Path, Right: r.Path})
		}
	}
	return out
}

func diffEnv(left, right []EnvEntry) []FieldChange {
	lm := indexEnv(left)
	rm := indexEnv(right)
	names := orderedUnion(envNames(left), envNames(right), EnvCatalog)
	out := make([]FieldChange, 0)
	for _, name := range names {
		l, lok := lm[name]
		r, rok := rm[name]
		lSet := lok && l.Set
		rSet := rok && r.Set
		switch {
		case !lSet && !rSet:
			continue
		case lSet && !rSet:
			out = append(out, FieldChange{Name: name, Change: ChangeOnlyLeft, Left: l.Value, Right: nil})
		case !lSet && rSet:
			out = append(out, FieldChange{Name: name, Change: ChangeOnlyRight, Left: nil, Right: r.Value})
		default:
			if deref(l.Value) == deref(r.Value) {
				continue
			}
			out = append(out, FieldChange{Name: name, Change: ChangeChanged, Left: l.Value, Right: r.Value})
		}
	}
	return out
}

func indexTools(items []ToolEntry) map[string]ToolEntry {
	m := make(map[string]ToolEntry, len(items))
	for _, t := range items {
		m[t.Name] = t
	}
	return m
}

func indexEnv(items []EnvEntry) map[string]EnvEntry {
	m := make(map[string]EnvEntry, len(items))
	for _, e := range items {
		m[e.Name] = e
	}
	return m
}

func toolNames(items []ToolEntry) []string {
	out := make([]string, len(items))
	for i, t := range items {
		out[i] = t.Name
	}
	return out
}

func envNames(items []EnvEntry) []string {
	out := make([]string, len(items))
	for i, e := range items {
		out[i] = e.Name
	}
	return out
}

func orderedUnion(a, b, preferred []string) []string {
	seen := map[string]bool{}
	out := make([]string, 0, len(a)+len(b))
	for _, n := range preferred {
		if containsName(a, n) || containsName(b, n) {
			if !seen[n] {
				seen[n] = true
				out = append(out, n)
			}
		}
	}
	for _, n := range a {
		if !seen[n] {
			seen[n] = true
			out = append(out, n)
		}
	}
	for _, n := range b {
		if !seen[n] {
			seen[n] = true
			out = append(out, n)
		}
	}
	return out
}

func containsName(ns []string, want string) bool {
	return slices.Contains(ns, want)
}

func deref(p *string) string {
	if p == nil {
		return ""
	}
	return *p
}
