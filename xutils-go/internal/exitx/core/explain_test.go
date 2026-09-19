package core

import "testing"

func TestExplain127(t *testing.T) {
	o := Explain("127")
	if o.ExitCode != ExitOK || o.Report == nil {
		t.Fatalf("outcome=%+v", o)
	}
	if o.Report.Value.Unsigned != 127 || o.Report.Value.Hex != "0x7F" {
		t.Fatalf("value=%+v", o.Report.Value)
	}
	if !hasMatch(o.Report, DomainPOSIX, "command_not_found") {
		t.Fatalf("matches=%+v", o.Report.Matches)
	}
	if o.Command != CommandName {
		t.Fatalf("command=%q", o.Command)
	}
}

func TestExplainAccessViolationAliases(t *testing.T) {
	for _, in := range []string{"0xC0000005", "0xc0000005", "3221225477", "-1073741819"} {
		o := Explain(in)
		if o.ExitCode != ExitOK || o.Report == nil {
			t.Fatalf("%s outcome=%+v", in, o)
		}
		if o.Report.Value.Unsigned != 0xC0000005 || o.Report.Value.Signed != -1073741819 {
			t.Fatalf("%s value=%+v", in, o.Report.Value)
		}
		if !hasMatch(o.Report, DomainNTStatus, "STATUS_ACCESS_VIOLATION") {
			t.Fatalf("%s matches=%+v", in, o.Report.Matches)
		}
	}
}

func TestExplainOneDualDomain(t *testing.T) {
	o := Explain("1")
	if o.ExitCode != ExitOK {
		t.Fatal(o.ExitCode)
	}
	if !hasMatch(o.Report, DomainPOSIX, "general_error") {
		t.Fatalf("缺 posix：%+v", o.Report.Matches)
	}
	if !hasMatch(o.Report, DomainWin32, "ERROR_INVALID_FUNCTION") {
		t.Fatalf("缺 win32：%+v", o.Report.Matches)
	}
	if got := domains(o.Report); len(got) < 2 || got[0] != DomainPOSIX || got[1] != DomainWin32 {
		t.Fatalf("域序 %v", got)
	}
}

func TestExplainFiveWin32Only(t *testing.T) {
	o := Explain("5")
	if o.ExitCode != ExitOK {
		t.Fatal(o.ExitCode)
	}
	if hasMatch(o.Report, DomainPOSIX, "general_error") {
		t.Fatalf("POSIX 常见表不含 5：%+v", o.Report.Matches)
	}
	if !hasMatch(o.Report, DomainWin32, "ERROR_ACCESS_DENIED") {
		t.Fatalf("缺 win32：%+v", o.Report.Matches)
	}
}

func TestExplain9009(t *testing.T) {
	o := Explain("9009")
	if o.ExitCode != ExitOK {
		t.Fatal(o.ExitCode)
	}
	if !hasMatch(o.Report, DomainWin32, "CMD_COMMAND_NOT_FOUND") {
		t.Fatalf("matches=%+v", o.Report.Matches)
	}
}

func TestExplainUnknownStillOK(t *testing.T) {
	o := Explain("42")
	if o.ExitCode != ExitOK || o.Report == nil {
		t.Fatalf("%+v", o)
	}
	if len(o.Report.Matches) != 0 {
		t.Fatalf("42 不应命中常见表：%+v", o.Report.Matches)
	}
	o = Explain("12345")
	if o.ExitCode != ExitOK || len(o.Report.Matches) != 0 {
		t.Fatalf("12345 %+v", o)
	}
}

func TestExplainSynthesizedSignal(t *testing.T) {
	o := Explain("129") // 128+1 SIGHUP，不在具名常见表
	if o.ExitCode != ExitOK {
		t.Fatal(o.ExitCode)
	}
	if !hasMatch(o.Report, DomainPOSIX, "SIGHUP") {
		t.Fatalf("matches=%+v", o.Report.Matches)
	}
}

func TestExplainInvalid(t *testing.T) {
	o := Explain("not-a-code")
	if o.ExitCode != ExitInvalidInput || o.Report != nil || o.Err == nil || o.Err.Code != CodeInvalidInput {
		t.Fatalf("%+v", o)
	}
}

func TestZeroHitsThreeDomains(t *testing.T) {
	o := Explain("0")
	if !hasMatch(o.Report, DomainPOSIX, "success") ||
		!hasMatch(o.Report, DomainWin32, "ERROR_SUCCESS") ||
		!hasMatch(o.Report, DomainNTStatus, "STATUS_SUCCESS") {
		t.Fatalf("matches=%+v", o.Report.Matches)
	}
}

func TestExplainDomainPosixFiltersWin32(t *testing.T) {
	o := ExplainWithDomains("1", []string{DomainPOSIX})
	if o.ExitCode != ExitOK || o.Report == nil {
		t.Fatalf("%+v", o)
	}
	if !hasMatch(o.Report, DomainPOSIX, "general_error") {
		t.Fatalf("缺 posix：%+v", o.Report.Matches)
	}
	if hasMatch(o.Report, DomainWin32, "ERROR_INVALID_FUNCTION") {
		t.Fatalf("不应含 win32：%+v", o.Report.Matches)
	}
	if len(o.Report.Matches) != 1 {
		t.Fatalf("matches=%+v", o.Report.Matches)
	}
}

func TestExplainDomainErrnoEmptyStillOK(t *testing.T) {
	o := ExplainWithDomains("1", []string{DomainErrno})
	if o.ExitCode != ExitOK || o.Report == nil || len(o.Report.Matches) != 0 {
		t.Fatalf("%+v", o)
	}
}

func TestExplainDomainRepeatableKeepsStableOrder(t *testing.T) {
	o := ExplainWithDomains("1", []string{DomainWin32, DomainPOSIX})
	if o.ExitCode != ExitOK {
		t.Fatal(o.ExitCode)
	}
	if got := domains(o.Report); len(got) != 2 || got[0] != DomainPOSIX || got[1] != DomainWin32 {
		t.Fatalf("域序应保持 posix→win32，得到 %v", got)
	}
}

func TestExplainDefaultUnchangedWhenNoDomain(t *testing.T) {
	all := Explain("1")
	filteredNil := ExplainWithDomains("1", nil)
	if len(all.Report.Matches) != len(filteredNil.Report.Matches) {
		t.Fatalf("缺省与 nil 过滤应相同：%d vs %d", len(all.Report.Matches), len(filteredNil.Report.Matches))
	}
}

func hasMatch(r *ExplainReport, domain, name string) bool {
	if r == nil {
		return false
	}
	for _, m := range r.Matches {
		if m.Domain == domain && m.Name == name && m.Meaning != "" {
			return true
		}
	}
	return false
}

func domains(r *ExplainReport) []string {
	var out []string
	for _, m := range r.Matches {
		out = append(out, m.Domain)
	}
	return out
}

func TestExplainLastOne(t *testing.T) {
	o := ExplainLast("1", true, nil)
	if o.ExitCode != ExitOK || o.Command != CommandLast || o.Report == nil {
		t.Fatalf("%+v", o)
	}
	if o.Report.Input != "1" || o.Report.Value.Unsigned != 1 {
		t.Fatalf("report=%+v", o.Report)
	}
	if !hasMatch(o.Report, DomainPOSIX, "general_error") || !hasMatch(o.Report, DomainWin32, "ERROR_INVALID_FUNCTION") {
		t.Fatalf("matches=%+v", o.Report.Matches)
	}
}

func TestExplainLastUnset(t *testing.T) {
	o := ExplainLast("", false, nil)
	if o.ExitCode != ExitInvalidInput || o.Command != CommandLast || o.Err == nil || o.Err.Code != CodeNoLast {
		t.Fatalf("%+v", o)
	}
	if o.Report != nil {
		t.Fatalf("result 应空：%+v", o.Report)
	}
}

func TestExplainRunOneMatchesExplicit(t *testing.T) {
	argv := []string{"cmd", "/c", "exit", "1"}
	o := ExplainRun(argv, 1, nil)
	if o.ExitCode != ExitOK || o.Command != CommandRun || o.Report == nil {
		t.Fatalf("%+v", o)
	}
	if o.Report.Input != "1" || o.Report.Value.Unsigned != 1 || o.Report.Code == nil || *o.Report.Code != 1 {
		t.Fatalf("report=%+v", o.Report)
	}
	if len(o.Report.Argv) != 4 || o.Report.Argv[0] != "cmd" {
		t.Fatalf("argv=%v", o.Report.Argv)
	}
	explicit := Explain("1")
	if o.Report.Value != explicit.Report.Value {
		t.Fatalf("value 应与 exitx 1 同位：run=%+v explicit=%+v", o.Report.Value, explicit.Report.Value)
	}
	if !hasMatch(o.Report, DomainPOSIX, "general_error") || !hasMatch(o.Report, DomainWin32, "ERROR_INVALID_FUNCTION") {
		t.Fatalf("matches=%+v", o.Report.Matches)
	}
	argv[0] = "mutated"
	if o.Report.Argv[0] != "cmd" {
		t.Fatal("argv 应拷贝")
	}
}

func TestExplainRunNegativeBits(t *testing.T) {
	o := ExplainRun([]string{"crash"}, -1073741819, nil)
	if o.ExitCode != ExitOK || o.Report == nil || o.Report.Value.Unsigned != 0xC0000005 {
		t.Fatalf("%+v", o)
	}
	if o.Report.Input != "-1073741819" || o.Report.Code == nil || *o.Report.Code != -1073741819 {
		t.Fatalf("input/code=%+v", o.Report)
	}
	if !hasMatch(o.Report, DomainNTStatus, "STATUS_ACCESS_VIOLATION") {
		t.Fatalf("matches=%+v", o.Report.Matches)
	}
}

func TestExplainRunDomainPosix(t *testing.T) {
	o := ExplainRun([]string{"false"}, 1, []string{DomainPOSIX})
	if o.ExitCode != ExitOK || o.Report == nil || len(o.Report.Matches) != 1 || o.Report.Matches[0].Domain != DomainPOSIX {
		t.Fatalf("%+v", o.Report)
	}
}
