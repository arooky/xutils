#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <vector>

namespace headx::core { enum class ZipFinding; }

namespace headx::output {

struct ErrorInfo {
    std::string code;
    std::string message;
};

struct PeSection {
    std::string name;
    std::uint32_t virtual_size = 0;
    std::uint32_t raw_size = 0;
};

struct PeExports {
    std::optional<std::string> name;
    std::optional<std::uint32_t> ordinal_base;
    std::optional<std::uint32_t> function_count;
    std::optional<std::uint32_t> name_count;
    std::vector<std::optional<std::string>> names;
};

struct PeDetail {
    std::string machine;
    std::string pe_format;
    std::optional<int> subsystem;
    std::optional<std::vector<PeSection>> sections;
    std::optional<std::vector<std::string>> imports;
    std::optional<std::vector<std::optional<std::string>>> delay_imports;
    std::optional<PeExports> exports;
};

struct ElfDetail {
    std::string elf_class;
    std::string endian;
    std::string type;
    std::string machine;
};

struct MachoLoadCommand {
    std::uint32_t cmd = 0;
    std::uint64_t offset = 0;
    std::uint32_t size = 0;
};

// kind 为 load/id/weak/reexport/lazy/upward/rpath。
// 版本与 timestamp 保留原始 uint32；rpath 或读不到时为 null。name 读不到时为 null。
struct MachoLink {
    std::uint32_t cmd = 0;
    std::uint64_t offset = 0;
    std::uint32_t size = 0;
    std::string kind;
    std::optional<std::string> name;
    std::optional<std::uint32_t> timestamp;
    std::optional<std::uint32_t> current_version;
    std::optional<std::uint32_t> compatibility_version;
};

struct MachoDetail {
    bool fat = false;
    std::optional<std::string> bits;
    std::string endian;
    std::optional<std::string> cpu;
    std::optional<std::string> filetype;
    std::optional<std::uint32_t> nfat_arch;
    std::optional<std::vector<MachoLoadCommand>> load_commands;
    std::optional<std::vector<MachoLink>> links;
};

struct WasmSection {
    std::uint32_t id = 0;
    std::uint64_t offset = 0;
    std::uint32_t size = 0;
    // has_name 为真时输出 name：有字符串（可为空）或 JSON null。未开启或不适用时为假，省略该键。
    bool has_name = false;
    std::optional<std::string> name;
};

struct WasmDetail {
    std::uint32_t version = 0;
    std::optional<std::vector<WasmSection>> sections;
};

struct PngChunk {
    std::string type;
    std::uint32_t length = 0;
};

struct PngDetail {
    std::optional<std::uint32_t> width;
    std::optional<std::uint32_t> height;
    std::optional<int> bit_depth;
    std::optional<int> color_type;
    std::optional<std::vector<PngChunk>> chunks;
};

struct JpegDetail {
    std::optional<std::uint32_t> width;
    std::optional<std::uint32_t> height;
};

struct GifDetail {
    std::string version;
    std::uint32_t width = 0;
    std::uint32_t height = 0;
};

struct WebpDetail {
    std::optional<std::uint32_t> width;
    std::optional<std::uint32_t> height;
};

struct BmpDetail {
    std::optional<std::int64_t> width;
    std::optional<std::uint64_t> height;
    std::optional<std::uint16_t> bits_per_pixel;
};

struct TiffDetail {
    std::string byte_order;
    bool bigtiff = false;
};

struct ZipDetail {
    bool local = false;
    std::optional<std::vector<std::string>> entries;
    std::optional<core::ZipFinding> diagnostic;
};

struct PdfDetail {
    std::string pdf_version;
};

struct JsonDetail {
    std::string top_level;
};

struct TextDetail {
    std::string encoding;
    std::optional<std::string> preview;
};

struct FileReport {
    std::string path;
    bool ok = true;
    std::optional<std::string> kind;
    std::optional<std::uint64_t> size;
    std::optional<std::string> modified;
    std::optional<std::string> magic;
    std::optional<std::uint64_t> bytes_read;
    // 仅 --hex 且条目成功时有值。空前缀为 ""。未开启或失败时省略，JSON 不写 null。
    std::optional<std::string> hex;
    std::optional<ErrorInfo> error;
    std::optional<PeDetail> pe;
    std::optional<ElfDetail> elf;
    std::optional<MachoDetail> macho;
    std::optional<WasmDetail> wasm;
    std::optional<PngDetail> png;
    std::optional<JpegDetail> jpeg;
    std::optional<GifDetail> gif;
    std::optional<WebpDetail> webp;
    std::optional<BmpDetail> bmp;
    std::optional<TiffDetail> tiff;
    std::optional<ZipDetail> zip;
    std::optional<PdfDetail> pdf;
    std::optional<JsonDetail> json;
    std::optional<TextDetail> text;
    int exit_code = 0;
};

struct InspectReport {
    std::vector<FileReport> files;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
};

struct RenderOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
};

}  // namespace headx::output
