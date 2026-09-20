#include "algorithm.hpp"

#include <algorithm>
#include <cctype>
#include <string>

namespace hashx::core {
namespace {

std::string ascii_lower(std::string_view in) {
    std::string out(in);
    std::transform(out.begin(), out.end(), out.begin(), [](unsigned char c) {
        return static_cast<char>(std::tolower(c));
    });
    return out;
}

}  // namespace

std::optional<Algorithm> parse_algorithm(std::string_view name) {
    const std::string key = ascii_lower(name);
    if (key == "md5") {
        return Algorithm::Md5;
    }
    if (key == "sha1") {
        return Algorithm::Sha1;
    }
    if (key == "sha256") {
        return Algorithm::Sha256;
    }
    if (key == "sha512") {
        return Algorithm::Sha512;
    }
    if (key == "blake3") {
        return Algorithm::Blake3;
    }
    return std::nullopt;
}

const char* algorithm_name(Algorithm algorithm) noexcept {
    switch (algorithm) {
        case Algorithm::Md5:
            return "md5";
        case Algorithm::Sha1:
            return "sha1";
        case Algorithm::Sha256:
            return "sha256";
        case Algorithm::Sha512:
            return "sha512";
        case Algorithm::Blake3:
            return "blake3";
    }
    return "sha256";
}

std::optional<Algorithm> algorithm_from_hex_length(std::size_t hex_chars) noexcept {
    switch (hex_chars) {
        case 32:
            return Algorithm::Md5;
        case 40:
            return Algorithm::Sha1;
        case 64:
            return Algorithm::Sha256;
        case 128:
            return Algorithm::Sha512;
        default:
            return std::nullopt;
    }
}

}  // namespace hashx::core
