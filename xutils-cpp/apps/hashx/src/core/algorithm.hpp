#pragma once

#include <optional>
#include <string_view>

namespace hashx::core {

enum class Algorithm {
    Md5,
    Sha1,
    Sha256,
    Sha512,
};

// 大小写不敏感。只接受 md5 / sha1 / sha256 / sha512，拒绝 sha-256 等带连字符写法。
std::optional<Algorithm> parse_algorithm(std::string_view name);

const char* algorithm_name(Algorithm algorithm) noexcept;

}  // namespace hashx::core
