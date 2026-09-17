package core

import "fmt"

// Explain 解析字面量并查表。解析失败退出 3；成功（含未收录）退出 0。
func Explain(raw string) Outcome {
	bits, input, errObj := Parse(raw)
	if errObj != nil {
		return Outcome{ExitCode: ExitInvalidInput, Err: errObj}
	}
	return Outcome{
		ExitCode: ExitOK,
		Report:   Lookup(input, bits),
	}
}

// Lookup 按位模式匹配常见表（设计文档 §2.2）。稳定序 posix → win32 → ntstatus。
func Lookup(input string, bits uint32) *ExplainReport {
	matches := make([]Match, 0, 4)
	matches = append(matches, posixMatches(bits)...)
	matches = append(matches, catalogMatches(bits, DomainWin32)...)
	matches = append(matches, catalogMatches(bits, DomainNTStatus)...)
	return &ExplainReport{
		Input:   input,
		Value:   ValueOf(bits),
		Matches: matches,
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
			Meaning: fmt.Sprintf("被信号 %d（128+%d）终止。", n, n),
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
