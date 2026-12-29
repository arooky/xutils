#include "envelope.hpp"

#include "core/sniff.hpp"
#include "core/zip_cd.hpp"
#include "version.hpp"

#include <nlohmann/json.hpp>

#ifdef _WIN32
#include <io.h>
#else
#include <unistd.h>
#endif

#include <cstdio>
#include <cstdlib>
#include <iomanip>
#include <sstream>

namespace headx::output {
namespace {

struct ZipExplanation {
    const char* status;
    const char* reason;
    const char* message;
    std::uint64_t limit = 0;
};

ZipExplanation explain(core::ZipFinding finding) {
    using enum core::ZipFinding;
    switch (finding) {
        case directory_read: return {"complete", "directory_read", "目录已列完，未校验文件内容"};
        case empty_directory: return {"empty", "empty_directory", "目录为空"};
        case end_not_found: return {"incomplete", "end_not_found", "未找到完整结束记录，无法确认目录"};
        case short_read: return {"incomplete", "short_read", "未能读完指定范围，无法确认目录"};
        case directory_bounds: return {"invalid", "directory_bounds", "目录偏移或长度不一致"};
        case entry_record: return {"invalid", "entry_record", "目录记录损坏"};
        case entry_count: return {"invalid", "entry_count", "目录条目数量不一致"};
        case zip64_record: return {"invalid", "zip64_record", "ZIP64 记录缺失或相互矛盾"};
        case multi_disk: return {"unsupported", "multi_disk", "不支持多卷目录"};
        case directory_extension: return {"unsupported", "directory_extension", "不支持此目录扩展"};
        case prefix_limit: return {"limited", "prefix_limit", "标准输入前缀未见结束记录，字节上限", core::kPrefixLimit};
        case directory_limit: return {"limited", "directory_limit", "目录未列完，字节上限", core::kMaxZipCdBytes};
        case entry_limit: return {"limited", "entry_limit", "目录未列完，条目上限", core::kMaxZipEntries};
    }
    std::abort();
}

nlohmann::json error_json(const ErrorInfo& e) {
    return nlohmann::json{{"code", e.code}, {"message", e.message}};
}

nlohmann::json envelope(bool ok, const nlohmann::json& result, const std::optional<ErrorInfo>& err) {
    nlohmann::json body;
    body["tool"] = headx::kToolName;
    body["version"] = headx::kToolVersion;
    body["command"] = "headx";
    body["ok"] = ok;
    body["result"] = result;
    if (err) {
        body["error"] = error_json(*err);
    } else {
        body["error"] = nullptr;
    }
    return body;
}

void dump(std::ostream& out, const nlohmann::json& body) {
    out << body.dump(2, ' ', false, nlohmann::json::error_handler_t::replace) << '\n';
}

bool stdout_tty() {
#ifdef _WIN32
    return _isatty(_fileno(stdout)) != 0;
#else
    return isatty(STDOUT_FILENO) != 0;
#endif
}

bool color_on(const RenderOptions& opts) {
    if (opts.no_color) {
        return false;
    }
    const char* nc = std::getenv("NO_COLOR");
    if (nc != nullptr && nc[0] != '\0') {
        return false;
    }
    return stdout_tty();
}

nlohmann::json opt_u64(const std::optional<std::uint64_t>& v) {
    return v ? nlohmann::json(*v) : nlohmann::json(nullptr);
}

nlohmann::json opt_str(const std::optional<std::string>& v) {
    return v ? nlohmann::json(*v) : nlohmann::json(nullptr);
}

nlohmann::json opt_u32(const std::optional<std::uint32_t>& v) {
    return v ? nlohmann::json(*v) : nlohmann::json(nullptr);
}

nlohmann::json opt_i64(const std::optional<std::int64_t>& v) {
    return v ? nlohmann::json(*v) : nlohmann::json(nullptr);
}

nlohmann::json opt_u16(const std::optional<std::uint16_t>& v) {
    return v ? nlohmann::json(*v) : nlohmann::json(nullptr);
}

nlohmann::json opt_int(const std::optional<int>& v) {
    return v ? nlohmann::json(*v) : nlohmann::json(nullptr);
}

nlohmann::json file_json(const FileReport& f) {
    nlohmann::json j;
    j["path"] = f.path;
    j["ok"] = f.ok;
    j["kind"] = opt_str(f.kind);
    j["size"] = opt_u64(f.size);
    j["modified"] = opt_str(f.modified);
    j["magic"] = opt_str(f.magic);
    j["bytes_read"] = opt_u64(f.bytes_read);
    if (f.hex) {
        j["hex"] = *f.hex;
    }
    j["error"] = f.error ? error_json(*f.error) : nlohmann::json(nullptr);
    if (f.pe) {
        nlohmann::json p = {{"machine", f.pe->machine},
                            {"pe_format", f.pe->pe_format},
                            {"subsystem", opt_int(f.pe->subsystem)}};
        if (f.pe->sections) {
            nlohmann::json arr = nlohmann::json::array();
            for (const auto& s : *f.pe->sections) {
                arr.push_back({{"name", s.name}, {"virtual_size", s.virtual_size}, {"raw_size", s.raw_size}});
            }
            p["sections"] = std::move(arr);
        }
        if (f.pe->imports) {
            p["imports"] = *f.pe->imports;
        }
        if (f.pe->delay_imports) {
            nlohmann::json arr = nlohmann::json::array();
            for (const auto& name : *f.pe->delay_imports) {
                arr.push_back(opt_str(name));
            }
            p["delay_imports"] = std::move(arr);
            p["exports"] = nullptr;
            if (f.pe->exports) {
                const auto& e = *f.pe->exports;
                nlohmann::json names = nlohmann::json::array();
                for (const auto& name : e.names) {
                    names.push_back(opt_str(name));
                }
                p["exports"] = {{"name", opt_str(e.name)}, {"ordinal_base", opt_u32(e.ordinal_base)},
                                {"function_count", opt_u32(e.function_count)}, {"name_count", opt_u32(e.name_count)},
                                {"names", std::move(names)}};
            }
        }
        j["pe"] = std::move(p);
    } else {
        j["pe"] = nullptr;
    }
    if (f.elf) {
        j["elf"] = {{"elf_class", f.elf->elf_class},
                    {"endian", f.elf->endian},
                    {"type", f.elf->type},
                    {"machine", f.elf->machine}};
    } else {
        j["elf"] = nullptr;
    }
    if (f.macho) {
        nlohmann::json m = {{"fat", f.macho->fat},
                            {"bits", opt_str(f.macho->bits)},
                            {"endian", f.macho->endian},
                            {"cpu", opt_str(f.macho->cpu)},
                            {"filetype", opt_str(f.macho->filetype)},
                            {"nfat_arch", opt_u32(f.macho->nfat_arch)}};
        if (f.macho->load_commands) {
            nlohmann::json arr = nlohmann::json::array();
            for (const auto& c : *f.macho->load_commands) {
                arr.push_back({{"cmd", c.cmd}, {"offset", c.offset}, {"size", c.size}});
            }
            m["load_commands"] = std::move(arr);
        }
        if (f.macho->links) {
            nlohmann::json arr = nlohmann::json::array();
            for (const auto& c : *f.macho->links) {
                arr.push_back({{"cmd", c.cmd},
                                {"offset", c.offset},
                                {"size", c.size},
                                {"kind", c.kind},
                                {"name", opt_str(c.name)},
                                {"timestamp", opt_u32(c.timestamp)},
                                {"current_version", opt_u32(c.current_version)},
                                {"compatibility_version", opt_u32(c.compatibility_version)}});
            }
            m["links"] = std::move(arr);
        }
        j["macho"] = std::move(m);
    } else {
        j["macho"] = nullptr;
    }
    if (f.wasm) {
        nlohmann::json w = {{"version", f.wasm->version}};
        if (f.wasm->sections) {
            nlohmann::json arr = nlohmann::json::array();
            for (const auto& s : *f.wasm->sections) {
                nlohmann::json item = {{"id", s.id}, {"offset", s.offset}, {"size", s.size}};
                if (s.has_name) {
                    if (s.name) {
                        item["name"] = *s.name;
                    } else {
                        item["name"] = nullptr;
                    }
                }
                arr.push_back(std::move(item));
            }
            w["sections"] = std::move(arr);
        }
        j["wasm"] = std::move(w);
    } else {
        j["wasm"] = nullptr;
    }
    if (f.png) {
        nlohmann::json p = {{"width", opt_u32(f.png->width)},
                            {"height", opt_u32(f.png->height)},
                            {"bit_depth", opt_int(f.png->bit_depth)},
                            {"color_type", opt_int(f.png->color_type)}};
        if (f.png->chunks) {
            nlohmann::json arr = nlohmann::json::array();
            for (const auto& c : *f.png->chunks) {
                arr.push_back({{"type", c.type}, {"length", c.length}});
            }
            p["chunks"] = std::move(arr);
        }
        j["png"] = std::move(p);
    } else {
        j["png"] = nullptr;
    }
    if (f.jpeg) {
        j["jpeg"] = {{"width", opt_u32(f.jpeg->width)}, {"height", opt_u32(f.jpeg->height)}};
    } else {
        j["jpeg"] = nullptr;
    }
    if (f.gif) {
        j["gif"] = {{"version", f.gif->version}, {"width", f.gif->width}, {"height", f.gif->height}};
    } else {
        j["gif"] = nullptr;
    }
    if (f.webp) {
        j["webp"] = {{"width", opt_u32(f.webp->width)}, {"height", opt_u32(f.webp->height)}};
    } else {
        j["webp"] = nullptr;
    }
    if (f.bmp) {
        j["bmp"] = {{"width", opt_i64(f.bmp->width)},
                    {"height", opt_u64(f.bmp->height)},
                    {"bits_per_pixel", opt_u16(f.bmp->bits_per_pixel)}};
    } else {
        j["bmp"] = nullptr;
    }
    if (f.tiff) {
        j["tiff"] = {{"byte_order", f.tiff->byte_order}, {"bigtiff", f.tiff->bigtiff}};
    } else {
        j["tiff"] = nullptr;
    }
    if (f.zip) {
        nlohmann::json z = {{"local", f.zip->local}};
        if (f.zip->entries) {
            z["entries"] = *f.zip->entries;
        }
        if (f.zip->diagnostic) {
            const auto d = explain(*f.zip->diagnostic);
            z["diagnostic"] = {{"status", d.status}, {"reason", d.reason}};
            if (d.limit) {
                z["diagnostic"]["limit"] = d.limit;
            }
        }
        j["zip"] = std::move(z);
    } else {
        j["zip"] = nullptr;
    }
    if (f.pdf) {
        j["pdf"] = {{"pdf_version", f.pdf->pdf_version}};
    } else {
        j["pdf"] = nullptr;
    }
    if (f.json) {
        j["json"] = {{"top_level", f.json->top_level}};
    } else {
        j["json"] = nullptr;
    }
    if (f.text) {
        j["text"] = {{"encoding", f.text->encoding}, {"preview", opt_str(f.text->preview)}};
    } else {
        j["text"] = nullptr;
    }
    return j;
}

std::string macho_version_text(std::uint32_t v) {
    return std::to_string(v >> 16) + "." + std::to_string((v >> 8) & 0xffu) + "." + std::to_string(v & 0xffu);
}

std::string opt_macho_version(const std::optional<std::uint32_t>& v) {
    return v ? macho_version_text(*v) : "null";
}

std::string opt_u32_text(const std::optional<std::uint32_t>& v) {
    return v ? std::to_string(*v) : "null";
}

std::string escape_wasm_name(std::string_view name) {
    static constexpr char kHex[] = "0123456789abcdef";
    std::string out;
    out.reserve(name.size() + 2);
    out.push_back('"');
    for (unsigned char c : name) {
        switch (c) {
            case '\\':
                out += "\\\\";
                break;
            case '"':
                out += "\\\"";
                break;
            case '\n':
                out += "\\n";
                break;
            case '\r':
                out += "\\r";
                break;
            case '\t':
                out += "\\t";
                break;
            default:
                if (c < 0x20 || c == 0x7F) {
                    out += "\\x";
                    out.push_back(kHex[c >> 4]);
                    out.push_back(kHex[c & 0x0F]);
                } else {
                    out.push_back(static_cast<char>(c));
                }
                break;
        }
    }
    out.push_back('"');
    return out;
}

std::string human_size(std::uint64_t n) {
    if (n < 1024) {
        return std::to_string(n) + " B";
    }
    static constexpr const char* kUnits[] = {"KiB", "MiB", "GiB", "TiB"};
    double v = static_cast<double>(n);
    int u = -1;
    while (v >= 1024.0 && u < 3) {
        v /= 1024.0;
        ++u;
    }
    std::ostringstream oss;
    oss << std::fixed << std::setprecision(1) << v << ' ' << kUnits[u];
    return oss.str();
}

std::string magic_spaced(std::string_view hex) {
    std::string out;
    for (std::size_t i = 0; i + 1 < hex.size(); i += 2) {
        if (!out.empty()) {
            out.push_back(' ');
        }
        out.append(hex.data() + i, 2);
    }
    return out;
}

void kv(std::ostream& out, std::string_view key, std::string_view value) {
    out << std::left << std::setw(12) << (std::string(key) + ":") << value << '\n';
}

void write_human_file(std::ostream& out, const FileReport& f, bool color) {
    kv(out, "Path", f.path);
    std::string kind = f.kind ? *f.kind : "-";
    if (color) {
        const char* c = (f.kind && *f.kind == "unknown") ? "\x1b[33m" : "\x1b[32m";
        kv(out, "Kind", std::string(c) + kind + "\x1b[0m");
    } else {
        kv(out, "Kind", kind);
    }
    if (f.size) {
        kv(out, "Size", human_size(*f.size));
    } else {
        kv(out, "Size", "-");
    }
    kv(out, "Modified", f.modified ? *f.modified : "-");
    if (f.magic) kv(out, "Magic", magic_spaced(*f.magic));
    if (f.pe) {
        kv(out, "Machine", f.pe->machine);
        kv(out, "Format", f.pe->pe_format);
        if (f.pe->subsystem) {
            kv(out, "Subsystem", std::to_string(*f.pe->subsystem));
        }
        if (f.pe->sections) {
            kv(out, "Sections", std::to_string(f.pe->sections->size()));
            for (const auto& s : *f.pe->sections) {
                out << "  " << s.name << ' ' << s.virtual_size << ' ' << s.raw_size << '\n';
            }
        }
        if (f.pe->imports) {
            kv(out, "Imports", std::to_string(f.pe->imports->size()));
            for (const auto& name : *f.pe->imports) {
                out << "  " << name << '\n';
            }
        }
    }
    if (f.pe && f.pe->delay_imports) {
        out << "Delay imports: " << f.pe->delay_imports->size() << '\n';
        for (const auto& name : *f.pe->delay_imports) {
            out << "  " << (name ? escape_wasm_name(*name) : "null") << '\n';
        }
        if (f.pe->exports) {
            const auto& e = *f.pe->exports;
            kv(out, "Exports", (e.name ? escape_wasm_name(*e.name) : "null") + " " +
                opt_u32_text(e.ordinal_base) + " " + opt_u32_text(e.function_count) + " " + opt_u32_text(e.name_count));
            for (const auto& name : e.names) {
                out << "  " << (name ? escape_wasm_name(*name) : "null") << '\n';
            }
        } else {
            kv(out, "Exports", "null");
        }
    }
    if (f.elf) {
        kv(out, "Class", f.elf->elf_class);
        kv(out, "Endian", f.elf->endian);
        kv(out, "Type", f.elf->type);
        kv(out, "Machine", f.elf->machine);
    }
    if (f.macho) {
        if (f.macho->fat) {
            kv(out, "Fat", "true");
            kv(out, "Endian", f.macho->endian);
            if (f.macho->nfat_arch) {
                kv(out, "Arches", std::to_string(*f.macho->nfat_arch));
            }
        } else {
            if (f.macho->bits) {
                kv(out, "Bits", *f.macho->bits);
            }
            kv(out, "Endian", f.macho->endian);
            if (f.macho->cpu) {
                kv(out, "Cpu", *f.macho->cpu);
            }
            if (f.macho->filetype) {
                kv(out, "Filetype", *f.macho->filetype);
            }
        }
        if (f.macho->load_commands) {
            kv(out, "Load cmds", std::to_string(f.macho->load_commands->size()));
            for (const auto& c : *f.macho->load_commands) {
                out << "  " << c.cmd << ' ' << c.offset << ' ' << c.size << '\n';
            }
        }
        if (f.macho->links) {
            kv(out, "Links", std::to_string(f.macho->links->size()));
            for (const auto& c : *f.macho->links) {
                out << "  " << c.kind << ' ' << c.cmd << ' ' << c.offset << ' ' << c.size << ' '
                    << (c.name ? escape_wasm_name(*c.name) : "null") << ' ' << opt_u32_text(c.timestamp) << ' '
                    << opt_macho_version(c.current_version) << ' ' << opt_macho_version(c.compatibility_version)
                    << '\n';
            }
        }
    }
    if (f.wasm) {
        kv(out, "Version", std::to_string(f.wasm->version));
        if (f.wasm->sections) {
            kv(out, "Sections", std::to_string(f.wasm->sections->size()));
            for (const auto& s : *f.wasm->sections) {
                out << "  " << s.id << ' ' << s.offset << ' ' << s.size;
                if (s.has_name) {
                    out << ' ' << (s.name ? escape_wasm_name(*s.name) : "null");
                }
                out << '\n';
            }
        }
    }
    if (f.png) {
        if (f.png->width && f.png->height) {
            kv(out, "Width", std::to_string(*f.png->width));
            kv(out, "Height", std::to_string(*f.png->height));
        }
        if (f.png->chunks) {
            kv(out, "Chunks", std::to_string(f.png->chunks->size()));
            for (const auto& c : *f.png->chunks) {
                out << "  " << c.type << ' ' << c.length << '\n';
            }
        }
    }
    if (f.jpeg) {
        if (f.jpeg->width && f.jpeg->height) {
            kv(out, "Width", std::to_string(*f.jpeg->width));
            kv(out, "Height", std::to_string(*f.jpeg->height));
        }
    }
    if (f.gif) {
        kv(out, "Version", f.gif->version);
        kv(out, "Width", std::to_string(f.gif->width));
        kv(out, "Height", std::to_string(f.gif->height));
    }
    if (f.webp) {
        if (f.webp->width && f.webp->height) {
            kv(out, "Width", std::to_string(*f.webp->width));
            kv(out, "Height", std::to_string(*f.webp->height));
        }
    }
    if (f.bmp) {
        if (f.bmp->width) {
            kv(out, "Width", std::to_string(*f.bmp->width));
        }
        if (f.bmp->height) {
            kv(out, "Height", std::to_string(*f.bmp->height));
        }
        if (f.bmp->bits_per_pixel) {
            kv(out, "Bits/pixel", std::to_string(*f.bmp->bits_per_pixel));
        }
    }
    if (f.tiff) {
        kv(out, "Byte order", f.tiff->byte_order);
        kv(out, "BigTIFF", f.tiff->bigtiff ? "true" : "false");
    }
    if (f.zip) {
        kv(out, "Local", f.zip->local ? "true" : "false");
        if (f.zip->diagnostic) {
            const auto d = explain(*f.zip->diagnostic);
            std::string description = std::string(d.status) + "  " + d.message;
            if (d.limit) {
                description += " " + std::to_string(d.limit);
            }
            kv(out, "ZIP", description);
        }
        if (f.zip->entries) {
            kv(out, "Entries", std::to_string(f.zip->entries->size()));
            for (const auto& name : *f.zip->entries) {
                out << "  " << name << '\n';
            }
        }
    }
    if (f.pdf) {
        kv(out, "PDF", f.pdf->pdf_version);
    }
    if (f.json) {
        kv(out, "JSON", f.json->top_level);
    }
    if (f.text) {
        kv(out, "Encoding", f.text->encoding);
        if (f.text->preview) kv(out, "Preview", escape_wasm_name(*f.text->preview));
    }
    if (f.hex) {
        out << "Hex:\n";
        constexpr std::size_t kBytesPerLine = 16;
        constexpr std::size_t kCharsPerLine = kBytesPerLine * 2;
        for (std::size_t i = 0; i < f.hex->size(); i += kCharsPerLine) {
            out << "  " << f.hex->substr(i, kCharsPerLine) << '\n';
        }
    }
}

}  // namespace

void write_error_envelope(std::ostream& out, std::string_view code, std::string_view message) {
    dump(out, envelope(false, nullptr, ErrorInfo{std::string(code), std::string(message)}));
}

void write_inspect(std::ostream& out, std::ostream& err, const InspectReport& report, const RenderOptions& opts) {
    if (opts.json) {
        nlohmann::json result = nullptr;
        if (!report.error || !report.files.empty()) {
            nlohmann::json files = nlohmann::json::array();
            for (const auto& f : report.files) {
                files.push_back(file_json(f));
            }
            result = nlohmann::json{{"files", std::move(files)}};
        }
        dump(out, envelope(report.exit_code == 0, result, report.error));
        return;
    }

    if (report.error && report.files.empty()) {
        err << "headx: " << report.error->message << '\n';
        return;
    }

    const bool color = color_on(opts);
    bool first = true;
    for (const auto& f : report.files) {
        if (!f.ok) {
            if (f.error) {
                err << "headx: " << f.error->message << '\n';
            }
            continue;
        }
        if (opts.quiet) {
            out << (f.kind ? *f.kind : "unknown") << '\n';
        } else {
            if (!first) {
                out << '\n';
            }
            first = false;
            write_human_file(out, f, color);
        }
        if (opts.verbose > 0 && f.bytes_read) {
            err << "bytes_read=" << *f.bytes_read << " path=" << f.path << '\n';
            if (opts.verbose > 1 && f.kind) {
                err << "kind=" << *f.kind << '\n';
            }
        }
    }
}

}  // namespace headx::output
