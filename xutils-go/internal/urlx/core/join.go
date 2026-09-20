package core

import "fmt"

// Join 把相对引用接到 base（(*url.URL).ResolveReference）。任一方非法 URI 为 invalid_input。
func Join(baseRaw, refRaw string) Outcome {
	return JoinWith(baseRaw, refRaw, false)
}

// JoinWith 与 Join 相同，normalize 为真时对 resolved 套 §2.2.1。
func JoinWith(baseRaw, refRaw string, normalize bool) Outcome {
	out := Outcome{Command: CommandJoin}

	baseURL, base, err := parseLiteral(baseRaw)
	if err != nil {
		out.ExitCode = ExitInvalidInput
		out.Err = qualifyJoinError("base", err)
		return out
	}
	refURL, ref, err := parseLiteral(refRaw)
	if err != nil {
		out.ExitCode = ExitInvalidInput
		out.Err = qualifyJoinError("ref", err)
		return out
	}

	resolved := baseURL.ResolveReference(refURL)
	out.ExitCode = ExitOK
	out.Join = &JoinReport{
		Base:        base,
		Ref:         ref,
		Resolved:    serialize(resolved, normalize),
		HostUnicode: hostUnicode(resolved.Hostname()),
	}
	return out
}

func qualifyJoinError(which string, err *Error) *Error {
	if err == nil {
		return nil
	}
	if err.Message == "URL/URI 为空" {
		return &Error{Code: err.Code, Message: fmt.Sprintf("%s URL/URI 为空", which)}
	}
	return &Error{Code: err.Code, Message: which + ": " + err.Message}
}
