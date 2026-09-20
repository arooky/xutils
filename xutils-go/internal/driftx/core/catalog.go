package core

// ToolCatalog 是冻结的常见工具名（设计文档 §2.5），顺序固定。v0.2–v0.4 不改名单；额外名走 --tools-file。
var ToolCatalog = []string{
	"git", "go", "python", "python3", "node", "dotnet", "cmake", "gcc", "docker", "pwsh",
}

// VersionArgs 返回该工具冻结的版本旗标（不含 argv0）。设计文档 §2.1.2 写死。
func VersionArgs(name string) []string {
	if name == "go" {
		return []string{"version"}
	}
	return []string{"--version"}
}

// EnvCatalog 是冻结的环境变量名（不含 PATH），顺序固定。v0.2 不改名单。
var EnvCatalog = []string{
	"PATHEXT", "HOME", "USERPROFILE", "GOPATH", "GOROOT", "JAVA_HOME",
	"PYTHONHOME", "PYTHONPATH", "NODE_PATH", "DOTNET_ROOT",
	"TEMP", "TMP", "SHELL", "COMSPEC", "USER", "USERNAME",
}
