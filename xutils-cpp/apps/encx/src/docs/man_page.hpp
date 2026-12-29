#pragma once

#include "version.hpp"

#include <string>
#include <string_view>

namespace encx::docs {

inline constexpr std::string_view kManBody = R"ENCX(.SH NAME
encx \- 文本编码与换行检查/转换
.SH SYNOPSIS
.B encx
[\fIoptions\fR] \fIpath\fR...
.br
.B encx
.I subcommand
[\fIoptions\fR]
.br
.B encx inspect
[\fIoptions\fR] \fIpath\fR...
.br
.B encx find
[\fB\-\-not\fR \fIencoding\fR] [\fIoptions\fR] \fIpath\fR...
.br
.B encx convert
\fB\-\-to\fR \fIencoding\fR [\fIoptions\fR] \fIpath\fR...
.br
.B encx newline
\fB\-\-to\fR \fIlf|crlf|cr\fR [\fIoptions\fR] \fIpath\fR...
.br
.B encx completion
.I bash|zsh|pwsh
.br
.B encx man
.SH DESCRIPTION
直接传入路径可只读检查。分别核对 BOM、Newline 和 Basis。
JSON 的 encoding_basis 说明判定依据。仅含 ASCII 字节时兼容 UTF-8，来源编码仍不确定。
空文件按 UTF-8 处理。文件头有 BOM 不保证正文有效。
改写前用 \-\-backup \-\-dry\-run 预览。换行和编码分步改写时请使用不同副本，避免旧备份冲突。
.PP
.B \-\-files0\-from
读取 UTF-8 路径清单，参数为普通文件或表示标准输入的 \-。
每项须非空并以 NUL 终止。保留空白、顺序和重复项，清单中的 \- 按文件名处理。
按原始 UTF-8 字节计，单项不含 NUL 最多 96 KiB，整单含全部 NUL 最多 16 MiB、100000 项。
超限时按完整的 NUL 记录拆批。
不能同时给出位置路径，空清单不读取目标。清单无效返回 3，不处理任何目标。
只供默认检查、inspect 和 find 使用，不能用于改写。
直接传入文件或目录时执行只读检查，与 inspect 使用同一结果模型。
第一个位置参数与子命令同名时优先选择命令；检查同名文件请使用 encx \-\- inspect。
单独 \- 从标准输入读取，默认入口不执行转换或写回。
.PP
.B encx
检查文本的编码、BOM 与换行，并在白名单内做编码转换或换行统一。
\fBinspect\fR / \fBfind\fR 只读。
\fBconvert\fR / \fBnewline\fR 对真实路径就地改写，对单独 \fB\-\fR 把结果写到 stdout。
\fBcompletion\fR / \fBman\fR 只向 stdout 输出静态脚本或 roff，不读取业务文件，不转换，不改写换行，不安装 profile。
.PP
检测白名单（inspect 的 \fB\-\-expect\-encoding\fR、 find 的 \fB\-\-not\fR、 newline 的 \fB\-\-from\fR）：utf-8、 utf8、 utf-8-bom、 utf8-bom、 utf-16le、 utf-16-le、 utf16le、 utf-16be、 utf-16-be、 utf16be、 gbk、 gb18030、 gb-18030。不含 iso-8859-1、 latin-1、 latin1、 shift-jis、 shift_jis、 sjis、 cp932、 ms932、 windows-1252、 cp1252。
convert 的 \fB\-\-from\fR / \fB\-\-to\fR 在上述名称之外另接受 iso-8859-1（别名 latin-1、 latin1）、 shift-jis（别名 shift_jis、 sjis）、 cp932（唯一别名 ms932）与 windows-1252（唯一别名 cp1252）。
CP932 不等于 Shift_JIS，Windows-1252 不等于 ISO-8859-1。名称只折叠 ASCII 大小写，固定使用 iconv CP932 / WINDOWS-1252。
映射依链接后端；CP932 的 8160 在 GNU libiconv 1.18 为 U+301C，在 glibc 为 U+FF5E，不声称接受全部 Windows 有效字节。
非法输入、不可逆转换与反向字节不一致均退出 3；windows-1252 的 81/8D/8F/90/9D 明确拒绝。
整份编解码成功后才输出或 backup / atomic_write；失败不输出部分转换体、不改原件、已有 .bak 或链接。
\fBauto\fR 只用于 convert / newline 的 \fB\-\-from\fR。
newline 的 \fB\-\-to\fR 只有 lf、crlf、cr。
inspect 的 \fB\-\-expect\-newline\fR 为 lf、crlf、cr、none。
.SH COMMANDS
.TP
\fBinspect\fR \fIpath\fR...
报告编码、BOM 与换行。可带 \fB\-\-expect\-encoding\fR、\fB\-\-expect\-newline\fR、\fB\-\-control\-characters\fR、\fB\-\-exclude\fR。
.TP
\fBfind\fR \fIpath\fR...
列出 canonical 编码不等于 \fB\-\-not\fR 的文件。缺省 utf-8。可带 \fB\-\-exclude\fR。
.TP
\fBconvert\fR \fIpath\fR...
白名单转码，并显式接受 iso-8859-1、shift-jis、cp932 与 windows-1252。\fB\-\-from\fR 默认 auto。\fB\-\-to\fR 必填且不含 auto。可带 \fB\-\-dry\-run\fR、\fB\-\-backup\fR、\fB\-\-exclude\fR。
.TP
\fBnewline\fR \fIpath\fR...
统一换行。\fB\-\-to\fR 只接受 lf、crlf、cr。\fB\-\-from\fR 默认 auto。可带 \fB\-\-dry\-run\fR、\fB\-\-backup\fR、\fB\-\-exclude\fR。
.TP
\fBcompletion\fR \fIbash|zsh|pwsh\fR
输出静态补全脚本。恰好一个 shell 名。不接受 \fB\-\-json\fR 与数据命令专属选项。
.TP
\fBman\fR
输出本页 roff。不接受位置参数，不接受 \fB\-\-json\fR 与数据命令专属选项。
.SH OPTIONS
\fB\-q\fR / \fB\-\-quiet\fR、\fB\-v\fR / \fB\-\-verbose\fR、\fB\-\-no\-color\fR 对工件命令静默无效果，不改变 stdout 字节。
\fB\-h\fR / \fB\-\-help\fR 与 \fB\-V\fR / \fB\-\-version\fR 保持帮助和版本。
数据命令的 \fB\-\-json\fR 仍输出 envelope。工件命令传入 \fB\-\-json\fR 或数据命令专属选项时退出码 2，stdout 为空，诊断在 stderr。
路由按已经解析到的子命令，\fBinspect man\fR 或路径 \fBcompletion\fR 仍是数据命令。
.TP
.B \-\-json
机器轨。仅 inspect / find / convert / newline。
.TP
\fB\-q\fR, \fB\-\-quiet\fR
只输出结果本身。与 \fB\-v\fR 同现时 \fB\-q\fR 优先。
.TP
\fB\-v\fR, \fB\-\-verbose\fR
详细信息写 stderr。可叠加。
.TP
.B \-\-no\-color
禁用颜色。顺序为该 flag、NO_COLOR、非 TTY。
.TP
\fB\-\-dry\-run\fR
仅 convert / newline。只报告，不写盘。
.TP
\fB\-\-backup\fR
仅 convert / newline 的真实路径写回前留同目录 .bak。
预检发现已有备份、重复输入或备份与输入冲突，整批不写入，预览也返回 3（backup_conflict）。
请先把旧备份移到输入目录外。即使排除 *.bak，也不会覆盖它。
执行中遇到同名备份，保留该原件并报告冲突，已完成项不回滚。
POSIX 备份权限受原件和创建权限限制，文件系统需支持同目录硬链接。
.TP
\fB\-\-exclude\fR \fIglob\fR
可重复。递归时排除相对路径。空模式或非法 glob 退出码 3。
.TP
\fB\-\-from\fR \fIauto|encoding\fR
仅 convert / newline。auto 只出现在这里。convert 另接受 iso-8859-1、shift-jis、cp932 与 windows-1252；newline 不接受。
.TP
\fB\-\-to\fR \fIvalue\fR
convert 为目标编码（不含 auto，另含 iso-8859-1、shift-jis、cp932 与 windows-1252）。newline 只为 lf、crlf、cr。
.TP
\fB\-\-not\fR \fIencoding\fR
仅 find。检测白名单编码，不含 auto、iso-8859-1、shift-jis、cp932、windows-1252 及其别名。
.TP
\fB\-\-expect\-encoding\fR \fIencoding\fR
仅 inspect。检测白名单，不含 auto、iso-8859-1、shift-jis、cp932、windows-1252 及其别名。
.TP
\fB\-\-expect\-newline\fR \fIlf|crlf|cr|none\fR
仅 inspect。
.TP
.B \-\-control\-characters
仅 inspect。报告 C0/C1/DEL，不含 TAB/LF/CR。
.TP
\fB\-h\fR, \fB\-\-help\fR
显示帮助。
.TP
\fB\-V\fR, \fB\-\-version\fR
显示版本。
.SH EXIT STATUS
.TP
.B 0
成功。含 completion / man 正常输出。
.TP
.B 1
一般性失败或结果为否。find 命中、expect 不匹配、部分失败。
.TP
.B 2
用法错误。含 completion 缺参、非法或多余参数，man 多余参数，以及向工件命令传入 \-\-json 或数据命令专属选项。
.TP
.B 3
输入无效。空路径、无法转码、非法 exclude 或备份路径冲突。
.TP
.B 4
资源不存在。
.TP
.B 5
权限不足。
.TP
.B 10\-63
工具自定义。暂无占用。
.TP
.B 124
超时。预留，本工具当前不会出现。
.SH SEE ALSO
iconv(1), dos2unix(1)
)ENCX";

inline std::string man_page() {
    std::string text = ".TH ENCX 1 \"2026-11-24\" \"encx ";
    text += encx::kToolVersion;
    text += "\" \"xutils\"\n";
    text.reserve(text.size() + kManBody.size());
    for (unsigned char c : kManBody) {
        if (c != '\r') {
            text.push_back(static_cast<char>(c));
        }
    }
    if (text.empty() || text.back() != '\n') {
        text.push_back('\n');
    }
    return text;
}

}  // namespace encx::docs
