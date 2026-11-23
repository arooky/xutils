#include "files_from.hpp"

#include "exit_codes.hpp"
#include "fsx.hpp"
#include "file_input.hpp"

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

FilesFromParse parse_fail_item(std::size_t index, std::string_view what) {
    FilesFromParse r;
    r.message = "路径清单第 " + std::to_string(index) + " 条" + std::string(what);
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

FilesFromParse parse_files0_from(std::string_view bytes) {
    if (bytes.empty()) {
        FilesFromParse r;
        r.message = "路径清单为空";
        return r;
    }
    if (bytes.back() != '\0') {
        FilesFromParse r;
        r.message = "路径清单不以 NUL 结尾";
        return r;
    }

    FilesFromParse parsed;
    std::size_t index = 1;
    std::size_t start = 0;
    while (start < bytes.size()) {
        const auto nul = bytes.find('\0', start);
        const auto record = bytes.substr(start, nul - start);
        if (record.empty()) {
            return parse_fail_item(index, "为空记录");
        }
        if (!valid_utf8(record)) {
            return parse_fail_item(index, "不是合法 UTF-8");
        }
        if (record == "-") {
            return parse_fail_item(index, "为 -：清单内不能引用标准输入（文件名为 - 请写 ./-）");
        }
        parsed.paths.emplace_back(record);
        start = nul + 1;
        if (start == bytes.size()) {
            break;
        }
        ++index;
    }
    parsed.ok = true;
    return parsed;
}

namespace {

enum class ListFormat { Lines, Nul };

FilesFromList read_path_records(std::istream* stream, std::string_view label, ListFormat format) {
    FilesFromList list;
    std::size_t number = 0;
    std::string message;
    const auto consume = [&](std::string_view record, bool terminated) {
        ++number;
        if (format == ListFormat::Lines && number == 1) record = skip_bom(record);
        if (format == ListFormat::Lines && terminated && !record.empty() && record.back() == '\r') record.remove_suffix(1);
        if (format == ListFormat::Nul && !terminated) message = "路径清单不以 NUL 结尾";
        else if (record.empty()) message = number == 1 && !terminated ? "路径清单为空" :
            (format == ListFormat::Lines ? parse_fail(number, "为空记录").message : parse_fail_item(number, "为空记录").message);
        else if (format == ListFormat::Lines && record.find('\r') != std::string_view::npos) message = parse_fail(number, "含裸 CR").message;
        else if (format == ListFormat::Lines && record.find('\0') != std::string_view::npos) message = parse_fail(number, "含 NUL").message;
        else if (!valid_utf8(record)) message = (format == ListFormat::Lines ? parse_fail(number, "不是合法 UTF-8") : parse_fail_item(number, "不是合法 UTF-8")).message;
        else if (record == "-") message = (format == ListFormat::Lines ? parse_fail(number, "为 -：清单内不能引用标准输入（文件名为 - 请写 ./-）") :
            parse_fail_item(number, "为 -：清单内不能引用标准输入（文件名为 - 请写 ./-）")).message;
        if (!message.empty()) return false;
        list.paths.emplace_back(record);
        return true;
    };
    const char delimiter = format == ListFormat::Nul ? '\0' : '\n';
    const bool read_ok = stream ? read_stream_records(*stream, delimiter, consume) : read_stdin_records(delimiter, consume);
    if (!read_ok) return list_fail(kExitNo, "io_error", "读取路径清单失败：" + std::string(label));
    if (!message.empty()) return list_fail(kExitInvalid, "invalid_input", std::move(message));
    if (list.paths.empty()) return list_fail(kExitInvalid, "invalid_input", "路径清单为空");
    list.ok = true;
    return list;
}

FilesFromList interpret_list(const StreamRead& read, std::string_view label, ListFormat format) {
    if (!read.ok) {
        return list_fail(kExitNo, "io_error", "读取路径清单失败：" + std::string(label));
    }
    auto parsed = format == ListFormat::Nul ? parse_files0_from(read.bytes) : parse_files_from(read.bytes);
    if (!parsed.ok) {
        return list_fail(kExitInvalid, "invalid_input", std::move(parsed.message));
    }
    FilesFromList list;
    list.ok = true;
    list.exit_code = kExitOk;
    list.paths = std::move(parsed.paths);
    return list;
}

FilesFromList open_list(std::string_view source, ListFormat format) {
    if (source == "-") {
        return read_path_records(nullptr, "标准输入", format);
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

    FileInput in(info.native);
    if (!in.ok()) {
        return list_fail(in.exit_code, in.error_code, "无法读取普通路径清单：" + std::string(source));
    }
    return read_path_records(&in.stream(), source, format);
}

}  // namespace

FilesFromList files_from_read(const StreamRead& read, std::string_view label) {
    return interpret_list(read, label, ListFormat::Lines);
}

FilesFromList load_files_from_stream(std::istream& in, std::string_view label) {
    return read_path_records(&in, label, ListFormat::Lines);
}

FilesFromList load_files_from(std::string_view source) {
    return open_list(source, ListFormat::Lines);
}

FilesFromList load_files0_from(std::string_view source) {
    return open_list(source, ListFormat::Nul);
}

}  // namespace hashx::core
