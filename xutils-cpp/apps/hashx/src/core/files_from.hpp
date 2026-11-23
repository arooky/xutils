#pragma once

#include "stream_read.hpp"
#include "disk_rows.hpp"

#include <istream>
#include <string>
#include <string_view>
#include <vector>

namespace hashx::core {

struct FilesFromParse {
    bool ok = false;
    DiskRows<std::string> paths;
    std::string message;
};

// 严格 UTF-8（可带 BOM）、LF/CRLF 分行；末行可无换行。记录原样保留：不 trim、不去引号、不展开。
// 空清单、空记录、非法 UTF-8、NUL、裸 CR、精确为 - 的记录均整体拒绝。
FilesFromParse parse_files_from(std::string_view bytes);

// 严格 UTF-8、NUL 分隔，整份必须以 NUL 结尾。不剥 BOM、不 trim。
// CR/LF 与开头 U+FEFF 属于路径内容。空输入、空记录、非法 UTF-8、未以 NUL 结尾、精确为 - 均整体拒绝。
FilesFromParse parse_files0_from(std::string_view bytes);

struct FilesFromList {
    bool ok = false;
    DiskRows<std::string> paths;
    int exit_code = 0;
    std::string error_code;
    std::string error_message;
};

// 读取失败 → io_error/1；解析失败 → invalid_input/3。label 只用于诊断文本。
FilesFromList files_from_read(const StreamRead& read, std::string_view label);

FilesFromList load_files_from_stream(std::istream& in, std::string_view label);

// 精确的 - 从 stdin 读清单；其余按路径打开，打开前拒绝目录、特殊文件及指向它们的链接。
FilesFromList load_files_from(std::string_view source);

// 与 load_files_from 同一套打开规则，解析走 parse_files0_from。
FilesFromList load_files0_from(std::string_view source);

}  // namespace hashx::core
