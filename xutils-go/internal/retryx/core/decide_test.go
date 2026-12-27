package core

import "testing"

func TestShouldRetry_DefaultNonZero(t *testing.T) {
	retry, fail := ShouldRetry(1, false, nil, nil)
	if !retry || fail {
		t.Fatalf("非 0 应重试：retry=%v fail=%v", retry, fail)
	}
	retry, fail = ShouldRetry(0, false, nil, nil)
	if retry || fail {
		t.Fatalf("0 且无 stderr 不应重试：retry=%v fail=%v", retry, fail)
	}
}

func TestShouldRetry_Whitelist(t *testing.T) {
	list := []int{1, 126}
	retry, _ := ShouldRetry(1, false, list, nil)
	if !retry {
		t.Fatal("白名单命中应重试")
	}
	retry, _ = ShouldRetry(2, false, list, nil)
	if retry {
		t.Fatal("白名单未命中不应重试")
	}
	retry, _ = ShouldRetry(0, false, list, nil)
	if retry {
		t.Fatal("成功且未命中白名单不应重试")
	}
	if retry, fail := ShouldRetry(0, false, []int{0}, nil); retry || fail {
		t.Fatal("--retry-on-exit 0 不应把成功改为重试")
	}
}

func TestShouldRetry_FailOnVeto(t *testing.T) {
	retry, fail := ShouldRetry(1, true, nil, []int{1})
	if retry || !fail {
		t.Fatalf("黑名单应一票否决（即使 stderr 命中）：retry=%v fail=%v", retry, fail)
	}
}

func TestShouldRetry_StderrOr(t *testing.T) {
	retry, fail := ShouldRetry(0, true, nil, nil)
	if !retry || fail {
		t.Fatalf("退出码 0 但 stderr 命中应重试：retry=%v fail=%v", retry, fail)
	}
	retry, _ = ShouldRetry(2, true, []int{1}, nil)
	if !retry {
		t.Fatal("不在白名单但 stderr 命中仍应重试")
	}
}
