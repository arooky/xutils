#pragma once

#include "algorithm.hpp"
#include "exit_codes.hpp"
#include "progress.hpp"

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>

namespace hashx::core {

struct FileHash {
    std::string path;
    std::optional<std::uint64_t> size;
    std::optional<std::string> hash;
    bool ok = false;
    std::string error_code;
    std::string error_message;
    int exit_code = kExitOk;
};

FileHash hash_file_path(std::string_view utf8_path, Algorithm algorithm, const ByteProgress& progress = {});
FileHash hash_stdin(Algorithm algorithm, const ByteProgress& progress = {});

const char* kind_error_code(int exit_code) noexcept;

}  // namespace hashx::core
