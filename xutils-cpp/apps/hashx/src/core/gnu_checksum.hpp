#pragma once

#include <string>
#include <string_view>
#include <vector>

namespace hashx::core {

struct GnuChecksumLine {
    std::string hash;  // 小写 hex
    std::string path;
};

struct GnuChecksumFile {
    std::string algorithm;
    std::vector<GnuChecksumLine> files;
};

struct ParseGnuResult {
    bool ok = false;
    std::string error_code;
    std::string error_message;
    GnuChecksumFile file;
};

// 解析 GNU md5sum/sha256sum 行文本：`<hex>  <path>` 或 `<hex> *<path>`。
// 剥 UTF-8 BOM；空行跳过；不支持行首 `\` 转义。
ParseGnuResult parse_gnu_checksum(std::string_view text);

// 剥 BOM 与文件头空白后，首字节是否为 `{`（JSON envelope 分流）。
bool looks_like_json_object(std::string_view text);

}  // namespace hashx::core
