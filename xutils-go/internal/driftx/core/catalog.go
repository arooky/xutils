package core

// ToolCatalog 是冻结的常见工具名（设计文档 §2.5），顺序固定。v0.2 不改名单。
var ToolCatalog = []string{
	"git", "go", "python", "python3", "node", "dotnet", "cmake", "gcc", "docker", "pwsh",
}

// EnvCatalog 是冻结的环境变量名（不含 PATH），顺序固定。v0.2 不改名单。
var EnvCatalog = []string{
	"PATHEXT", "HOME", "USERPROFILE", "GOPATH", "GOROOT", "JAVA_HOME",
	"PYTHONHOME", "PYTHONPATH", "NODE_PATH", "DOTNET_ROOT",
	"TEMP", "TMP", "SHELL", "COMSPEC", "USER", "USERNAME",
}
