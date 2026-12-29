#pragma once
#include "disk_rows.hpp"

#include <string>
#include <string_view>
#include <vector>

namespace hashx::core {

struct GnuChecksumLine {
    std::string hash;  // 小写 hex
    std::string path;
};
inline auto row_fields(GnuChecksumLine& row) { return std::tie(row.hash, row.path); }

struct GnuChecksumFile {
    std::string algorithm;
    DiskRows<GnuChecksumLine> files;
};

struct ParseGnuResult {
    bool ok = false;
    std::string error_code;
    std::string error_message;
    GnuChecksumFile file;
};

// 解析 GNU md5sum/sha256sum 行文本：`<hex>  <path>` 或 `<hex> *<path>`。
// 路径中禁止 NUL，Windows 还要求合法 UTF-8。剥文件头 BOM；空行跳过；不支持行首 `\` 转义。
ParseGnuResult parse_gnu_checksum(std::string_view text);
ParseGnuResult parse_gnu_checksum_stream(std::istream& input);

// 剥 BOM 与文件头空白后，首字节是否为 `{`（JSON envelope 分流）。
bool looks_like_json_object(std::string_view text);

}  // namespace hashx::core
