#pragma once

#include "algorithm.hpp"
#include "progress.hpp"

#include <cstdint>
#include <istream>
#include <string>

namespace hashx::core {

struct Digest {
    bool ok = false;
    std::string hex;
    std::string error_message;
    std::uint64_t bytes = 0;
};

// 流式读取 in（二进制语义），按块喂给 OpenSSL EVP（md5/sha*）或 blake3_hasher。调用方负责把文件以 binary 打开。
Digest digest_stream(std::istream& in, Algorithm algorithm, const ByteProgress& progress = {});

}  // namespace hashx::core
