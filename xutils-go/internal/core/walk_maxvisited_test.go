package core

import (
	"path/filepath"
	"strings"
	"testing"
)

// 本文件覆盖 --max-visited 护栏（文档 §5.10）的 core 层单测。

// TestStatPath_MaxVisited_LimitsInFollowMode 验证 -L --max-visited 1 时只允许 1 个 visited 目录，
// 超出的目录被跳过并产生 max_visited_exceeded 错误。
func TestStatPath_MaxVisited_LimitsInFollowMode(t *testing.T) {
	tree := buildFixture(t)
	// 标准 tree 有子目录 empty, other, sub（按字母序）。
	// -L --max-visited 1：第一个目录（empty）通过，后续（other, sub）超限。
	rep, e := StatPath(tree, WalkOptions{Follow: true, MaxVisited: 1})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}

	// 应有 max_visited_exceeded 错误
	exceededCount := 0
	for _, we := range rep.Errors {
		if we.Code == CodeMaxVisitedExceeded {
			exceededCount++
		}
	}
	if exceededCount < 1 {
		t.Errorf("应至少有 1 条 max_visited_exceeded 错误，实际 errors=%+v", rep.Errors)
	}

	// bytes 应小于完整遍历的 4600（因为部分目录被跳过）
	if rep.Bytes >= 4600 {
		t.Errorf("--max-visited 1 应跳过部分目录，Bytes=%d 应 < 4600", rep.Bytes)
	}
}

// TestStatPath_MaxVisited_ZeroMeansUnlimited 验证 MaxVisited=0 表示无限制（等价于不设该选项）。
func TestStatPath_MaxVisited_ZeroMeansUnlimited(t *testing.T) {
	tree := buildFixture(t)
	rep, e := StatPath(tree, WalkOptions{Follow: true, MaxVisited: 0})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	// 无限制时应完整遍历
	if rep.Bytes != 4600 {
		t.Errorf("MaxVisited=0 应无限制：Bytes=%d, 期望 4600", rep.Bytes)
	}
	if len(rep.Errors) != 0 {
		t.Errorf("MaxVisited=0 不应产生错误，实际=%+v", rep.Errors)
	}
}

// TestStatPath_MaxVisited_NotAffectNonFollowMode 验证 --max-visited 在非 follow 模式下不生效。
func TestStatPath_MaxVisited_NotAffectNonFollowMode(t *testing.T) {
	tree := buildFixture(t)
	// 不带 Follow：即使 MaxVisited=1，也不应有任何限制（visited 机制只在 follow 模式下激活）。
	rep, e := StatPath(tree, WalkOptions{Follow: false, MaxVisited: 1})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	if rep.Bytes != 4600 {
		t.Errorf("非 follow 模式下 MaxVisited 不应生效：Bytes=%d, 期望 4600", rep.Bytes)
	}
	if len(rep.Errors) != 0 {
		t.Errorf("非 follow 模式下不应产生 max_visited 错误，实际=%+v", rep.Errors)
	}
}

// TestStatPath_MaxVisited_Trace 验证超限时 trace 回调被触发。
func TestStatPath_MaxVisited_Trace(t *testing.T) {
	tree := buildFixture(t)
	var traces []string
	_, e := StatPath(tree, WalkOptions{
		Follow:     true,
		MaxVisited: 1,
		Trace:      collectTrace(&traces),
	})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	found := false
	for _, tr := range traces {
		if strings.Contains(tr, "max-visited") {
			found = true
			break
		}
	}
	if !found {
		t.Errorf("trace 应含 max-visited 超限信息，实际 traces=%v", traces)
	}
}

// TestStatPath_MaxVisited_LargeEnough 验证 MaxVisited 足够大时不触发限制。
func TestStatPath_MaxVisited_LargeEnough(t *testing.T) {
	tree := buildFixture(t)
	// tree 有 4 个子目录（empty, other, sub, deep），设 MaxVisited=100 足够大。
	rep, e := StatPath(tree, WalkOptions{Follow: true, MaxVisited: 100})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	if rep.Bytes != 4600 {
		t.Errorf("MaxVisited 足够大时应完整遍历：Bytes=%d, 期望 4600", rep.Bytes)
	}
	for _, we := range rep.Errors {
		if we.Code == CodeMaxVisitedExceeded {
			t.Errorf("不应有 max_visited_exceeded 错误：%+v", we)
		}
	}
}

// TestStatPath_MaxVisited_ErrorPath 验证超限错误的 Path 字段指向被跳过的目录。
func TestStatPath_MaxVisited_ErrorPath(t *testing.T) {
	tree := buildFixture(t)
	rep, e := StatPath(tree, WalkOptions{Follow: true, MaxVisited: 1})
	if e != nil {
		t.Fatalf("StatPath 致命错误：%v", e)
	}
	for _, we := range rep.Errors {
		if we.Code != CodeMaxVisitedExceeded {
			continue
		}
		// S10：聚合错误的 Path 是顶层路径（汇总"另有 N 个被跳过"，不对应单个子目录），跳过其 Path 断言。
		if we.Path == tree {
			continue
		}
		// 首次超限错误：Path 应是 tree 下某个子目录的完整路径。
		rel, relErr := filepath.Rel(tree, we.Path)
		if relErr != nil {
			t.Errorf("max_visited_exceeded 的 Path 应在 tree 下：%s", we.Path)
		} else if rel == "." || rel == ".." {
			t.Errorf("max_visited_exceeded 的 Path 应是子目录：%s", we.Path)
		}
	}
}
