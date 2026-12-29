package core

import (
	"fmt"
	"strconv"
)

// Explain 解析字面量并查表（全部命中域）。解析失败退出 3；成功（含未收录）退出 0。
func Explain(raw string) Outcome {
	return ExplainWithDomains(raw, nil)
}

// ExplainWithDomains 与 Explain 相同，但只保留 domains 中的命中。
// domains 为 nil/空表示不过滤（与 v0.1 兼容）。调用方须先 ParseDomainTokens。
func ExplainWithDomains(raw string, domains []string) Outcome {
	bits, input, errObj := Parse(raw)
	if errObj != nil {
		return Outcome{Command: CommandName, ExitCode: ExitInvalidInput, Err: errObj}
	}
	return Outcome{
		Command:  CommandName,
		ExitCode: ExitOK,
		Report:   Lookup(input, bits, domains),
	}
}

// ExplainLast 把 LASTEXITCODE 环境值当十进制整数解释（设计文档 §2.1.2）。
// present=false 表示变量未设置。查表与 ExplainWithDomains 相同，command 为 last。
func ExplainLast(raw string, present bool, domains []string) Outcome {
	bits, input, errObj := ParseLast(raw, present)
	if errObj != nil {
		return Outcome{Command: CommandLast, ExitCode: ExitInvalidInput, Err: errObj}
	}
	return Outcome{
		Command:  CommandLast,
		ExitCode: ExitOK,
		Report:   Lookup(input, bits, domains),
	}
}

// ExplainRun 把已取得的子进程退出码交给现有查表（设计文档 §2.1.3）。
// bits 为 uint32(exitCode)（负 Windows 码按补码）。exitx 自身退出码恒为 0。
func ExplainRun(argv []string, exitCode int, domains []string) Outcome {
	bits := uint32(exitCode)
	input := strconv.Itoa(exitCode)
	report := Lookup(input, bits, domains)
	report.Argv = append([]string(nil), argv...)
	code := exitCode
	report.Code = &code
	return Outcome{
		Command:  CommandRun,
		ExitCode: ExitOK,
		Report:   report,
	}
}

// Lookup 按位模式匹配常见表（设计文档 §2.2）。稳定序 posix → win32 → ntstatus。
// domains 为 nil/空表示不过滤。
func Lookup(input string, bits uint32, domains []string) *ExplainReport {
	matches := make([]Match, 0, 4)
	matches = append(matches, posixMatches(bits)...)
	matches = append(matches, catalogMatches(bits, DomainWin32)...)
	matches = append(matches, catalogMatches(bits, DomainNTStatus)...)
	return &ExplainReport{
		Input:   input,
		Value:   ValueOf(bits),
		Matches: filterMatches(matches, domains),
	}
}

func posixMatches(bits uint32) []Match {
	if bits > 255 {
		return nil
	}
	if hit := catalogMatches(bits, DomainPOSIX); len(hit) > 0 {
		return hit
	}
	// 128 已在表中；129–159 合成为 128+n。
	if bits >= 129 && bits <= 159 {
		n := int(bits - 128)
		name := posixSignals[n]
		if name == "" {
			name = fmt.Sprintf("signal_%d", n)
		}
		return []Match{{
			Domain:  DomainPOSIX,
			Name:    name,
			Meaning: fmt.Sprintf("按 Shell 约定可表示信号 %d（128+%d），仅凭数字无法确认。", n, n),
		}}
	}
	return nil
}

func catalogMatches(bits uint32, domain string) []Match {
	var out []Match
	for _, e := range catalog {
		if e.bits == bits && e.domain == domain {
			out = append(out, Match{Domain: e.domain, Name: e.name, Meaning: e.meaning})
		}
	}
	return out
}

// ExplainSignal 保留真实终止信号，不将它送入退出码查表。
func ExplainSignal(argv []string, signal TerminationSignal) Outcome {
	return Outcome{
		Command:  CommandRun,
		ExitCode: ExitOK,
		Report:   &ExplainReport{Argv: append([]string(nil), argv...), Signal: &signal, Matches: []Match{}},
	}
}
