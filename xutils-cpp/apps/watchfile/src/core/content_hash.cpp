#include "content_hash.hpp"

#include "fsx.hpp"

#include <array>
#include <fstream>
#include <iomanip>
#include <sstream>
#include <system_error>

#include <openssl/evp.h>

namespace watchfile::core {
namespace {

std::string to_hex_lower(const unsigned char* data, unsigned int len) {
    std::ostringstream oss;
    oss << std::hex << std::setfill('0');
    for (unsigned int i = 0; i < len; ++i) {
        oss << std::setw(2) << static_cast<int>(data[i]);
    }
    return oss.str();
}

}  // namespace

std::filesystem::path event_full_path(const std::filesystem::path& watch_dir, std::string_view rel) {
    if (rel.empty()) {
        return watch_dir;
    }
    return watch_dir / utf8_to_path(rel);
}

std::optional<std::string> sha256_file(const std::filesystem::path& native) {
    std::error_code ec;
    if (!std::filesystem::is_regular_file(native, ec) || ec) {
        return std::nullopt;
    }

    std::ifstream in;
#ifdef _WIN32
    in.open(native.wstring(), std::ios::binary);
#else
    in.open(native, std::ios::binary);
#endif
    if (!in) {
        return std::nullopt;
    }

    EVP_MD_CTX* ctx = EVP_MD_CTX_new();
    if (ctx == nullptr) {
        return std::nullopt;
    }
    if (EVP_DigestInit_ex(ctx, EVP_sha256(), nullptr) != 1) {
        EVP_MD_CTX_free(ctx);
        return std::nullopt;
    }

    std::array<char, 64 * 1024> buf{};
    while (in) {
        in.read(buf.data(), static_cast<std::streamsize>(buf.size()));
        const auto n = in.gcount();
        if (n > 0) {
            if (EVP_DigestUpdate(ctx, buf.data(), static_cast<size_t>(n)) != 1) {
                EVP_MD_CTX_free(ctx);
                return std::nullopt;
            }
        }
    }
    if (in.bad()) {
        EVP_MD_CTX_free(ctx);
        return std::nullopt;
    }

    std::array<unsigned char, EVP_MAX_MD_SIZE> out{};
    unsigned int out_len = 0;
    if (EVP_DigestFinal_ex(ctx, out.data(), &out_len) != 1) {
        EVP_MD_CTX_free(ctx);
        return std::nullopt;
    }
    EVP_MD_CTX_free(ctx);
    return to_hex_lower(out.data(), out_len);
}

bool HashFilter::should_drop(const RawEvent& e, const std::filesystem::path& watch_dir,
                             std::optional<std::string>& hex_out) {
    hex_out = std::nullopt;
    if (e.kind == EventKind::Deleted) {
        last.erase(e.path);
        return false;
    }
    if (e.kind == EventKind::Renamed && e.old_path) {
        last.erase(*e.old_path);
    }

    const auto full = event_full_path(watch_dir, e.path);
    const auto hex = sha256_file(full);
    hex_out = hex;
    if (!hex) {
        return false;
    }
    const auto it = last.find(e.path);
    if (it != last.end() && it->second == *hex) {
        return true;
    }
    last[e.path] = *hex;
    return false;
}

}  // namespace watchfile::core
