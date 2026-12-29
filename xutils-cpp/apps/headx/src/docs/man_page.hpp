#pragma once

#include "version.hpp"

#include <string>
#include <string_view>

namespace headx::docs {

inline constexpr std::string_view kManBody = R"HEADX(.SH NAME
headx \- 面向结构的文件头查看器
.SH SYNOPSIS
.B headx
[\fIoptions\fR] \fIpath\fR...
.br
.B headx completion
.I bash|zsh|pwsh
.br
.B headx man
.SH DESCRIPTION
.B \-\-files0\-from
读取 UTF-8 路径清单，参数为普通文件或表示标准输入的 \-。
每项须非空并以 NUL 终止。保留空白、顺序和重复项，清单中的 \- 按文件名处理。
按原始 UTF-8 字节计，单项不含 NUL 最多 96 KiB，整单含全部 NUL 最多 16 MiB、100000 项。
超限时按完整的 NUL 记录拆批。
不能同时给出位置路径，空清单不读取目标。清单无效返回 3，不处理任何目标。
.B headx
根据文件头魔数与少量固定字段报告结构类型。默认只读，不创建、不覆盖、不删除、不执行输入文件。
\fBcompletion\fR / \fBman\fR 只向 stdout 输出静态脚本或 roff，不读取业务文件。
第一个位置参数恰好是 completion 或 man 时进入工件命令；要检查同名文件，写成 \fBheadx \-\- man\fR 或 \fBheadx ./man\fR。
.PP
\fB\-\-macho\-links\fR 只检视 thin Mach-O 的动态链接元数据：LC_LOAD_DYLIB、LC_ID_DYLIB、LC_LOAD_WEAK_DYLIB、LC_REEXPORT_DYLIB、LC_LAZY_LOAD_DYLIB、LC_LOAD_UPWARD_DYLIB 与 LC_RPATH。
可单独使用，也可与 \fB\-\-load\-commands\fR 同用，二者共用一次命令遍历。
不进入 fat slice，不解析依赖图，不展开 @rpath，不加载或执行被检查文件，不写回。
JSON 保留 timestamp 与版本的原始 uint32；人类轨把版本格式化成 X.Y.Z。rpath 的这三个字段为 null。
命令头有效但名称损坏、截断、非法 UTF-8 或超出预算时，该项仍保留，取不到的字段为 null。
.SH OPTIONS
.TP
.B \-\-json
机器轨 JSON。工件命令不接受。
.TP
\fB\-q\fR, \fB\-\-quiet\fR
只输出 kind。不改变工件命令的 stdout。
.TP
\fB\-v\fR, \fB\-\-verbose\fR
详细信息写 stderr。可叠加。不改变工件命令的 stdout。
.TP
.B \-\-no\-color
禁用颜色。顺序为该 flag、NO_COLOR、非 TTY。
.TP
.B \-\-entries
列出 ZIP 中央目录文件名。
.TP
.B \-\-diagnose
与 \-\-entries 同用，说明目录已列完、确认为空、结构矛盾、输入不足、不支持或达到上限。
标准输入只看前 64 KiB，中央目录最多 16 MiB、100000 项。成功识别后仍返回 0。
JSON 见 zip.diagnostic.status、reason 和仅在达到上限时出现的 limit。不会解压或验证内容。
.TP
.B \-\-chunks
列出 png 在 IHDR 之后的 chunk 类型与长度。
.TP
.B \-\-pe
列出 PE 节表与导入 DLL 名。非 PE 退出码 3，优先于 \-\-macho\-links 与 \-\-load\-commands。
.TP
.B \-\-sections
列出 wasm section 的 id、偏移与 payload 长度。
.TP
.B \-\-custom\-names
与 \-\-sections 同用，读取 wasm 自定义节名称。
.TP
.B \-\-load\-commands
列出 thin Mach-O load command 的 cmd、偏移与 cmdsize。fat 为空数组。
.TP
.B \-\-macho\-links
列出 thin Mach-O 依赖库、install name 与 rpath。fat 的 links 为空数组。非 Mach-O 忽略。
.TP
.B \-\-pe\-links
列出 PE delay-load DLL 与导出表摘要、导出名。非 PE 忽略，可单用或与 \-\-pe 同用。
不解析导入符号、bound import、forwarder 目标、地址或序号表。
名称至多扫描 4097 字节（含 NUL），正文严格 UTF-8，单文件名称扫描预算 1 MiB，失败扫描也计入。
至多 100000 个 delay 描述符与 100000 个导出名，截断或名称失败保留已解析部分，取不到为 null，退出码仍为 0。
stdin 只用已有 64 KiB 前缀；文件仅有界 seek 必要字段，跨度不计入 bytes_read。不传时不加 delay_imports / exports 键。
人类轨输出 Delay imports 与 Exports 两段，quiet 仍只有 kind。
.TP
\fB\-\-preview\fR
显示文件头至多 8 字节和文本首行预览。默认不展示这些内容，详细模式也不展示。
.TP
\fB\-\-hex\fR \fIN\fR
预览已读原始前缀。N 为 1–4096 的十进制整数。
.TP
\fB\-h\fR, \fB\-\-help\fR
显示帮助。
.TP
\fB\-V\fR, \fB\-\-version\fR
显示版本。
.SH EXIT STATUS
.TP
.B 0
成功。含 macho、macho 与 PE 链接检视、completion 与 man。
.TP
.B 1
一般性失败或结果为否。
.TP
.B 2
用法错误。含 completion 缺参或非法 shell、man 多余参数，以及工件命令上的 \-\-json 或数据选项。
.TP
.B 3
输入无效。目录，或对非 PE 使用 \-\-pe。
.TP
.B 4
资源不存在。
.TP
.B 5
权限不足。
.TP
.B 124
超时。预留，当前不会出现。
.SH EXAMPLES
查看 Windows 可执行文件 app.exe 的延迟加载 DLL 和导出信息。
.PP
.B headx \-\-pe\-links app.exe
.PP
非 PE 忽略该选项，输出与默认相同。
.SH SEE ALSO
file(1)
)HEADX";

inline std::string man_page() {
    std::string text = ".TH HEADX 1 \"2026-11-15\" \"headx ";
    text += headx::kToolVersion;
    text += "\" \"xutils\"\n";
    text.reserve(text.size() + kManBody.size() + 1);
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

}  // namespace headx::docs
