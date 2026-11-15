#include "digest.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <iomanip>
#include <memory>
#include <sstream>

#include <blake3.h>
#include <openssl/evp.h>

namespace hashx::core {
namespace {

const EVP_MD* evp_for(Algorithm algorithm) {
    switch (algorithm) {
        case Algorithm::Md5:
            return EVP_md5();
        case Algorithm::Sha1:
            return EVP_sha1();
        case Algorithm::Sha256:
            return EVP_sha256();
        case Algorithm::Sha512:
            return EVP_sha512();
        case Algorithm::Blake3:
            break;
    }
    return EVP_sha256();
}

std::string to_hex_lower(const unsigned char* data, unsigned int len) {
    std::ostringstream oss;
    oss << std::hex << std::setfill('0');
    for (unsigned int i = 0; i < len; ++i) {
        oss << std::setw(2) << static_cast<int>(data[i]);
    }
    return oss.str();
}

}  // namespace

Digest digest_stream(std::istream& in, Algorithm algorithm, const ByteProgress& progress) {
    Digest result;
    std::array<char, 64 * 1024> buf{};

    if (algorithm == Algorithm::Blake3) {
        blake3_hasher hasher;
        blake3_hasher_init(&hasher);
        while (in) {
            in.read(buf.data(), static_cast<std::streamsize>(buf.size()));
            const auto n = in.gcount();
            if (n > 0) {
                result.bytes += static_cast<std::uint64_t>(n);
                blake3_hasher_update(&hasher, buf.data(), static_cast<size_t>(n));
                if (progress) {
                    progress(result.bytes);
                }
            }
        }
        if (in.bad()) {
            result.error_message = "读取输入失败";
            return result;
        }
        std::array<std::uint8_t, BLAKE3_OUT_LEN> out{};
        blake3_hasher_finalize(&hasher, out.data(), out.size());
        result.ok = true;
        result.hex = to_hex_lower(out.data(), static_cast<unsigned int>(out.size()));
        return result;
    }

    const EVP_MD* md = evp_for(algorithm);
    std::unique_ptr<EVP_MD_CTX, decltype(&EVP_MD_CTX_free)> ctx(EVP_MD_CTX_new(), EVP_MD_CTX_free);
    if (ctx == nullptr) {
        result.error_message = "无法创建哈希上下文";
        return result;
    }
    if (EVP_DigestInit_ex(ctx.get(), md, nullptr) != 1) {
        result.error_message = "无法初始化哈希算法";
        return result;
    }

    while (in) {
        in.read(buf.data(), static_cast<std::streamsize>(buf.size()));
        const auto n = in.gcount();
        if (n > 0) {
            result.bytes += static_cast<std::uint64_t>(n);
            if (progress) {
                progress(result.bytes);
            }
            if (EVP_DigestUpdate(ctx.get(), buf.data(), static_cast<size_t>(n)) != 1) {
                result.error_message = "哈希更新失败";
                return result;
            }
        }
    }
    if (in.bad()) {
        result.error_message = "读取输入失败";
        return result;
    }

    std::array<unsigned char, EVP_MAX_MD_SIZE> out{};
    unsigned int out_len = 0;
    if (EVP_DigestFinal_ex(ctx.get(), out.data(), &out_len) != 1) {
        result.error_message = "哈希结束失败";
        return result;
    }

    result.ok = true;
    result.hex = to_hex_lower(out.data(), out_len);
    return result;
}

}  // namespace hashx::core
