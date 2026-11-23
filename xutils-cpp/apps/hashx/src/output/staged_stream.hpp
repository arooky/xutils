#pragma once
#include "core/disk_rows.hpp"
#include <array>
#include <ostream>
#include <streambuf>

namespace hashx::output {
struct OutputChunk { std::string path; std::string bytes; };
inline auto row_fields(OutputChunk& chunk) { return std::tie(chunk.path, chunk.bytes); }

// 在完整结果可用之前不写stdout。块数据写入私有分页工作区，不把整个JSON重新积累到内存。
class StagedBuffer final : public std::streambuf {
public:
    StagedBuffer() { setp(buffer_.data(), buffer_.data() + buffer_.size()); }
    void copy_to(std::ostream& out) {
        sync();
        for (const auto& chunk : chunks_) out.write(chunk.bytes.data(), static_cast<std::streamsize>(chunk.bytes.size()));
    }
protected:
    int sync() override {
        if (pptr() != pbase()) {
            chunks_.push_back({{}, std::string(pbase(), pptr())});
            setp(buffer_.data(), buffer_.data() + buffer_.size());
        }
        return 0;
    }
    int_type overflow(int_type value) override {
        sync();
        if (!traits_type::eq_int_type(value, traits_type::eof())) { *pptr() = traits_type::to_char_type(value); pbump(1); }
        return traits_type::not_eof(value);
    }
private:
    std::array<char, 8192> buffer_{};
    core::DiskRows<OutputChunk> chunks_;
};
}
