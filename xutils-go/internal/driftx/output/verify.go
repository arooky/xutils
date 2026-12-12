package output

import (
	"fmt"
	"strings"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

var requirementStatus = map[string]string{
	"ok":                  "符合",
	"tool_not_found":      "未在搜索路径中找到",
	"tool_lookup_failed":  "查找受限或失败，无法确认",
	"version_not_probed":  "未检查版本，确认工具可信后可加 --probe-version",
	"version_timeout":     "版本查询超时",
	"version_unavailable": "无法取得版本",
	"version_mismatch":    "版本首行不符",
	"env_unset":           "变量未设置",
	"env_empty":           "变量为空",
	"env_nonempty":        "变量非空",
	"path_missing":        "PATH 缺少该项",
	"path_present":        "PATH 含有不应出现的条目",
}

func FormatVerify(r *core.VerifyReport, quiet bool) string {
	var b strings.Builder
	if !quiet {
		fmt.Fprintf(&b, "项目环境要求共 %d 项，未满足 %d 项\n", len(r.Checks), r.Failed)
	}
	for _, c := range r.Checks {
		if quiet && c.Status == "ok" {
			continue
		}
		fmt.Fprintf(&b, "%s[%d]", c.Kind, c.Index)
		if c.Name != "" {
			fmt.Fprintf(&b, " %s", c.Name)
		}
		fmt.Fprintf(&b, "\t%s\n", requirementStatus[c.Status])
	}
	return b.String()
}
