#pragma once

#include <cstddef>
#include <optional>
#include <string_view>

namespace hashx::core {

enum class Algorithm {
    Md5,
    Sha1,
    Sha256,
    Sha512,
    Blake3,
};

// 大小写不敏感。只接受 md5 / sha1 / sha256 / sha512 / blake3，拒绝 sha-256 / blake-3 / b3。
std::optional<Algorithm> parse_algorithm(std::string_view name);

const char* algorithm_name(Algorithm algorithm) noexcept;

// 由 GNU 校验和 hex 长度推导算法：32/40/64/128。
std::optional<Algorithm> algorithm_from_hex_length(std::size_t hex_chars) noexcept;

}  // namespace hashx::core
