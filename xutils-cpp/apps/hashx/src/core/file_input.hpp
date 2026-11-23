#pragma once
#include <filesystem>
#include <istream>
#include <memory>
#include <string>

namespace hashx::core {
// 打开后按实际句柄复核类型；POSIX非阻塞open避免预检查后的FIFO替换使查询挂起。
class FileInput {
public:
    explicit FileInput(const std::filesystem::path& path);
    ~FileInput();
    FileInput(const FileInput&) = delete;
    FileInput& operator=(const FileInput&) = delete;
    bool ok() const { return exit_code == 0; }
    std::istream& stream();
    int exit_code = 0;
    std::string error_code;
private:
    struct Buffer;
    std::unique_ptr<Buffer> buffer_;
};
}
