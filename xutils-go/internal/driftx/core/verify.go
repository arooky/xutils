package core

import (
	"errors"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
)

type VerifyReport struct {
	Satisfied bool               `json:"satisfied"`
	Failed    int                `json:"failed"`
	Checks    []RequirementCheck `json:"checks"`
}

type RequirementCheck struct {
	Kind   string `json:"kind"`
	Index  int    `json:"index"`
	Name   string `json:"name,omitempty"`
	Status string `json:"status"`
}

// Verify 只收集规则所需状态。原始目录、版本、变量值与系统错误不进入报告。
func Verify(path string, probe Probe, probeVersion bool) Outcome {
	out := Outcome{Command: "verify"}
	windows := osIsWindows(probe.GOOS)
	rules, e := readRequirements(path, windows)
	if e != nil {
		out.Err = e
		out.ExitCode = ExitCodeFor(e)
		return out
	}
	report := &VerifyReport{Checks: make([]RequirementCheck, 0, len(rules))}
	var entries map[string]bool
	for _, r := range rules {
		if probe.Context != nil && probe.Context.Err() != nil {
			return out
		}
		row := RequirementCheck{Kind: r.kind, Index: r.index, Name: r.name, Status: "ok"}
		switch r.kind {
		case "tool":
			row.Status = verifyTool(r, probe, probeVersion)
		case "env":
			state := envState(probe.LookupEnv(r.name))
			if state != r.expected {
				row.Status = "env_" + state
			}
		case "path":
			row.Name = ""
			if entries == nil {
				entries = make(map[string]bool)
				raw, _ := probe.LookupEnv("PATH")
				for _, entry := range filepath.SplitList(raw) {
					entries[normalizePathEntry(entry, windows, true)] = true
				}
			}
			present := entries[normalizePathEntry(r.name, windows, true)]
			if present && r.expected == "absent" {
				row.Status = "path_present"
			}
			if !present && r.expected == "present" {
				row.Status = "path_missing"
			}
		}
		if row.Status != "ok" {
			report.Failed++
		}
		report.Checks = append(report.Checks, row)
	}
	report.Satisfied = report.Failed == 0
	out.Verify = report
	if !report.Satisfied {
		out.Err = &Error{Code: CodeRequirementsNotMet, Message: "项目环境要求未全部满足，请查看逐项结果"}
		out.ExitCode = ExitDiffer
	}
	return out
}

func verifyTool(r requirement, p Probe, enabled bool) string {
	path, err := p.LookPath(r.name)
	if errors.Is(err, exec.ErrNotFound) || errors.Is(err, os.ErrNotExist) {
		return "tool_not_found"
	}
	if err != nil || strings.TrimSpace(path) == "" {
		return "tool_lookup_failed"
	}
	if r.expected == "" {
		return "ok"
	}
	if !enabled {
		return "version_not_probed"
	}
	if p.Context != nil && p.Context.Err() != nil {
		return "version_unavailable"
	}
	result := p.VersionOf(path, VersionArgs(r.name), DefaultVersionTimeout)
	switch {
	case result.TimedOut:
		return "version_timeout"
	case result.NonZero || result.StartErr != "" || result.Line == "":
		return "version_unavailable"
	case result.Line != r.expected:
		return "version_mismatch"
	default:
		return "ok"
	}
}
