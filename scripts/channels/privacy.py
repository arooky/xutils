"""在已核验的便携目录内检查常见个人构建路径。只返回相对文件名，不打印命中内容。"""
from pathlib import Path
import re


# 归一化路径分隔符和 ASCII 大小写。托管环境只放行标准目录前缀，
# 不因某个程序含 runner 路径就跳过其余内容。
_PRIVATE = re.compile(
    rb"/home/(?!runner/(?:work|\.cache|\.dotnet|\.nuget|\.local|\.cargo|\.rustup)/)"
    rb"|/users/(?!runneradmin/(?:appdata/local/temp|\.dotnet|\.nuget|\.cargo|\.rustup)/)"
    rb"|/(?:documents and settings|private/var/folders|root)/"
    rb"|/(?:\.ci-local|\.codex/worktrees|\.git/xutils-workflow)/"
    rb"|(?::|/mnt/[a-z])/(?:projects|repos|workspaces?|development|dev|src|source|scoopglobal|scoop)/"
    rb"|:/(?!(?:a|__w|program files(?: \(x86\))?|windows|users)/)"
    rb"[^/:\x00\r\n]{1,100}/[^\x00\r\n]{0,480}\.(?:pdb|lib|obj)\b"
)

# Pathx 在两端均包含演示路径转换的帮助。只认实际命令行中的固定示例，
# 不排除相同用户目录下的其他文件，或其他二进制里的相同路径。
_EXAMPLE = re.compile(
    rb'pathx commonpath --as windows "c:/users/a" "c:/users/b"'
    rb'|pathx join --as windows "c:/" users alice +# [^\x00\r\n/]{1,12}c:/users/alice(?=[\x00\r\n])'
    rb'|pathx convert "(?:c:/users/user/project|c:/eusers/euser/eproject)" (?:--|/-/-)to wsl'
    rb' +# [^\x00\r\n/]{1,12}/mnt/c/users/user/project(?=[\x00\r\n])'
)


def _personal(data: bytes, pathx: bool) -> bool:
    def matches(text):
        if pathx:
            text = _EXAMPLE.sub(b"", text)
        return _PRIVATE.search(text) is not None

    normalized = data.lower().replace(b"\\", b"/")
    if matches(normalized):
        return True
    # PE/ELF 和对象文件里的宽字符串未必从偶数字节起始。保留 NUL 分隔，
    # 避免把互不相关的两个字符串拼接为一条路径。
    if b"/\x00" in normalized:
        for offset in (0, 1):
            wide = normalized[offset:].decode("utf-16-le", "replace")
            if matches(wide.encode("ascii", "replace")):
                return True
    return False


def inspect_payloads(root: Path, production: bool) -> list[str]:
    """输入已由交付入口核对完整性及文件白名单。覆盖两个平台与 Encx 重链材料。"""
    hits = []
    for platform in ("win-x64", "linux-x64"):
        folders = [root / platform / "bin"]
        if platform == "win-x64":
            folders.append(root / platform / "materials/encx/relink")
        for folder in folders:
            if folder.is_symlink():
                raise ValueError("不允许通过目录链接检查分发文件")
            for path in folder.iterdir():
                if (path.is_symlink() or not path.is_file()
                        or not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9._-]*", path.name)):
                    raise ValueError("分发文件名称或类型异常")
                if folder.name == "relink" and path.suffix.lower() not in (".lib", ".obj"):
                    continue
                if _personal(path.read_bytes(), path.name in ("pathx", "pathx.exe")):
                    hits.append(path.relative_to(root).as_posix())
    if hits and production:
        raise ValueError(f"{len(hits)} 个二进制文件含个人开发路径，禁止正式发布")
    return sorted(hits)
