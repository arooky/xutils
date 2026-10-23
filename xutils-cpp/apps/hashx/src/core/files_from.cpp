#include "files_from.hpp"

#include "exit_codes.hpp"
#include "fsx.hpp"

#include <fstream>
#include <utility>

namespace hashx::core {
namespace {

std::string_view skip_bom(std::string_view text) {
    if (text.size() >= 3 && static_cast<unsigned char>(text[0]) == 0xEF &&
        static_cast<unsigned char>(text[1]) == 0xBB && static_cast<unsigned char>(text[2]) == 0xBF) {
        text.remove_prefix(3);
    }
    return text;
}

// 拒绝 overlong、代理区与超出 U+10FFFF 的码点。
bool valid_utf8(std::string_view s) {
    std::size_t i = 0;
    while (i < s.size()) {
        const auto c = static_cast<unsigned char>(s[i]);
        if (c < 0x80) {
            ++i;
            continue;
        }
        std::size_t len = 0;
        char32_t cp = 0;
        char32_t min = 0;
        if ((c & 0xE0) == 0xC0) {
            len = 2;
            cp = c & 0x1F;
            min = 0x80;
        } else if ((c & 0xF0) == 0xE0) {
            len = 3;
            cp = c & 0x0F;
            min = 0x800;
        } else if ((c & 0xF8) == 0xF0) {
            len = 4;
            cp = c & 0x07;
            min = 0x10000;
        } else {
            return false;
        }
        if (len > s.size() - i) {
            return false;
        }
        for (std::size_t k = 1; k < len; ++k) {
            const auto b = static_cast<unsigned char>(s[i + k]);
            if ((b & 0xC0) != 0x80) {
                return false;
            }
            cp = (cp << 6) | (b & 0x3F);
        }
        if (cp < min || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF)) {
            return false;
        }
        i += len;
    }
    return true;
}

FilesFromParse parse_fail(std::size_t line, std::string_view what) {
    FilesFromParse r;
    r.message = "路径清单第 " + std::to_string(line) + " 行" + std::string(what);
    return r;
}

FilesFromList list_fail(int exit_code, std::string_view code, std::string message) {
    FilesFromList r;
    r.exit_code = exit_code;
    r.error_code = std::string(code);
    r.error_message = std::move(message);
    return r;
}

}  // namespace

FilesFromParse parse_files_from(std::string_view bytes) {
    const auto text = skip_bom(bytes);
    if (text.empty()) {
        FilesFromParse r;
        r.message = "路径清单为空";
        return r;
    }

    FilesFromParse parsed;
    std::size_t line = 1;
    std::size_t start = 0;
    while (start < text.size()) {
        const auto nl = text.find('\n', start);
        const auto end = nl == std::string_view::npos ? text.size() : nl;
        auto record = text.substr(start, end - start);
        if (nl != std::string_view::npos && !record.empty() && record.back() == '\r') {
            record.remove_suffix(1);
        }
        if (record.find('\r') != std::string_view::npos) {
            return parse_fail(line, "含裸 CR");
        }
        if (record.find('\0') != std::string_view::npos) {
            return parse_fail(line, "含 NUL");
        }
        if (!valid_utf8(record)) {
            return parse_fail(line, "不是合法 UTF-8");
        }
        if (record.empty()) {
            return parse_fail(line, "为空记录");
        }
        if (record == "-") {
            return parse_fail(line, "为 -：清单内不能引用标准输入（文件名为 - 请写 ./-）");
        }
        parsed.paths.emplace_back(record);
        if (nl == std::string_view::npos) {
            break;
        }
        start = nl + 1;
        ++line;
    }
    parsed.ok = true;
    return parsed;
}

FilesFromList files_from_read(const StreamRead& read, std::string_view label) {
    if (!read.ok) {
        return list_fail(kExitNo, "io_error", "读取路径清单失败：" + std::string(label));
    }
    auto parsed = parse_files_from(read.bytes);
    if (!parsed.ok) {
        return list_fail(kExitInvalid, "invalid_input", std::move(parsed.message));
    }
    FilesFromList list;
    list.ok = true;
    list.exit_code = kExitOk;
    list.paths = std::move(parsed.paths);
    return list;
}

FilesFromList load_files_from_stream(std::istream& in, std::string_view label) {
    return files_from_read(read_stream_fully(in), label);
}

FilesFromList load_files_from(std::string_view source) {
    if (source == "-") {
        return files_from_read(read_stdin_fully(), "标准输入");
    }
    const auto info = inspect_path(source);
    switch (info.kind) {
        case PathKind::RegularFile:
            break;
        case PathKind::Missing:
            return list_fail(kExitNotFound, "not_found", "路径清单不存在：" + std::string(source));
        case PathKind::Permission:
            return list_fail(kExitPermission, "permission_denied", "路径清单权限不足：" + std::string(source));
        case PathKind::Directory:
            return list_fail(kExitInvalid, "invalid_input", "路径清单是目录：" + std::string(source));
        case PathKind::IoError:
            return list_fail(kExitNo, "io_error", info.message);
        case PathKind::Empty:
            return list_fail(kExitInvalid, "invalid_input", "路径清单的路径为空");
        case PathKind::NotRegular:
            return list_fail(kExitInvalid, "invalid_input", "路径清单不是普通文件：" + std::string(source));
    }

    std::ifstream in;
#ifdef _WIN32
    in.open(info.native.wstring(), std::ios::binary);
#else
    in.open(info.native, std::ios::binary);
#endif
    if (!in) {
        return list_fail(kExitPermission, "permission_denied", "无法读取路径清单：" + std::string(source));
    }
    return load_files_from_stream(in, source);
}

}  // namespace hashx::core
