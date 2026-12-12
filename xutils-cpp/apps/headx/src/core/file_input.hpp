#pragma once
#include <cstdint>
#include <filesystem>
#include <istream>
#include <memory>
#include <optional>
#include <string>

namespace headx::core {
// 同一个普通文件句柄提供类型、元数据、前缀与随机访问；不按路径重开。
class FileInput {
public:
    explicit FileInput(const std::filesystem::path& path, bool path_list = false);
    ~FileInput();
    FileInput(const FileInput&) = delete;
    FileInput& operator=(const FileInput&) = delete;
    std::istream& stream();
    int exit_code = 0;
    std::string error_code;
    std::optional<std::uint64_t> size;
    std::optional<std::string> modified;
private:
    struct Buffer;
    std::unique_ptr<Buffer> buffer_;
};
}
