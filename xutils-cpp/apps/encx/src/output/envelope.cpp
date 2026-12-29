#include "envelope.hpp"

#include "core/encoding.hpp"
#include "version.hpp"

#include <nlohmann/json.hpp>

#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#else
#include <unistd.h>
#endif

#include <cstdlib>
#include <cstdio>
#include <iomanip>
#include <sstream>
#include <string>

namespace encx::output {
namespace {

struct BasisText {
    const char* name;
    const char* description;
};

BasisText describe_basis(core::EncodingBasis basis) {
    using enum core::EncodingBasis;
    switch (basis) {
        case Empty: return {"empty", "空文件，无法推断来源编码"};
        case Bom: return {"bom", "文件头含 BOM，不保证正文有效"};
        case Ascii: return {"ascii", "仅含 ASCII 字节，兼容 UTF-8，无法确定来源编码"};
        case Utf8: return {"utf8", "包含多字节字符，通过 UTF-8 校验"};
        case Heuristic: return {"heuristic", "按字节分布或结构推断，转码前请核对来源"};
        case Binary: return {"binary", "含 NUL，未识别为文本"};
        case Unknown: break;
    }
    return {"unknown", "未识别出支持的编码"};
}

nlohmann::json error_json(const ErrorInfo& e) {
    return nlohmann::json{{"code", e.code}, {"message", e.message}};
}

nlohmann::json envelope(std::string_view command, bool ok, const nlohmann::json& result,
                        const std::optional<ErrorInfo>& err) {
    nlohmann::json body;
    body["tool"] = encx::kToolName;
    body["version"] = encx::kToolVersion;
    body["command"] = command;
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

nlohmann::json opt_str(const std::optional<std::string>& v) {
    return v ? nlohmann::json(*v) : nlohmann::json(nullptr);
}

nlohmann::json opt_u64(const std::optional<std::uint64_t>& v) {
    return v ? nlohmann::json(*v) : nlohmann::json(nullptr);
}

nlohmann::json inspect_file_json(const FileReport& f) {
    nlohmann::json j;
    j["path"] = f.path;
    j["ok"] = f.ok;
    j["encoding"] = opt_str(f.encoding);
    j["newline"] = f.newline;
    j["bom"] = opt_str(f.bom);
    j["binary"] = f.binary;
    j["valid_utf8"] = f.valid_utf8;
    j["encoding_basis"] = f.encoding_basis ? nlohmann::json(describe_basis(*f.encoding_basis).name)
                                            : nlohmann::json(nullptr);
    j["size"] = opt_u64(f.size);
    j["error"] = f.error ? error_json(*f.error) : nlohmann::json(nullptr);
    if (f.report_controls) {
        j["has_control_characters"] = f.has_control_characters;
        j["control_character_count"] = f.control_character_count;
    }
    return j;
}

nlohmann::json convert_file_json(const FileReport& f) {
    nlohmann::json j;
    j["path"] = f.path;
    j["ok"] = f.ok;
    j["encoding_from"] = opt_str(f.encoding_from);
    j["encoding_to"] = opt_str(f.encoding_to);
    j["changed"] = f.changed;
    j["error"] = f.error ? error_json(*f.error) : nlohmann::json(nullptr);
    return j;
}

nlohmann::json newline_file_json(const FileReport& f) {
    nlohmann::json j;
    j["path"] = f.path;
    j["ok"] = f.ok;
    j["encoding"] = opt_str(f.encoding);
    j["newline_from"] = opt_str(f.newline_from);
    j["newline_to"] = opt_str(f.newline_to);
    j["changed"] = f.changed;
    j["error"] = f.error ? error_json(*f.error) : nlohmann::json(nullptr);
    return j;
}

void kv(std::ostream& out, std::string_view key, std::string_view value) {
    out << std::left << std::setw(12) << (std::string(key) + ":") << value << '\n';
}

std::string bom_spaced(std::string_view hex) {
    std::string o;
    for (std::size_t i = 0; i + 1 < hex.size(); i += 2) {
        if (!o.empty()) {
            o.push_back(' ');
        }
        o.append(hex.data() + i, 2);
    }
    for (char& c : o) {
        if (c >= 'a' && c <= 'f') {
            c = static_cast<char>(c - 'a' + 'A');
        }
    }
    return o;
}

std::string encoding_display(const FileReport& f) {
    if (!f.encoding) {
        return f.binary ? "binary" : "unknown";
    }
    if (*f.encoding == "utf-8") {
        return "UTF-8";
    }
    if (*f.encoding == "utf-8-bom") {
        return "UTF-8 with BOM";
    }
    if (*f.encoding == "utf-16le") {
        return "UTF-16LE";
    }
    if (*f.encoding == "utf-16be") {
        return "UTF-16BE";
    }
    if (*f.encoding == "gbk") {
        return "GBK";
    }
    if (*f.encoding == "gb18030") {
        return "GB18030";
    }
    return *f.encoding;
}

void write_human_inspect(std::ostream& out, const FileReport& f, bool color) {
    kv(out, "File", f.path);
    std::string enc = encoding_display(f);
    if (color) {
        kv(out, "Encoding", std::string("\x1b[32m") + enc + "\x1b[0m");
    } else {
        kv(out, "Encoding", enc);
    }
    if (f.encoding_basis) kv(out, "Basis", describe_basis(*f.encoding_basis).description);
    std::string nl = f.newline;
    if (nl == "lf") {
        nl = "LF";
    } else if (nl == "crlf") {
        nl = "CRLF";
    } else if (nl == "cr") {
        nl = "CR";
    }
    kv(out, "Newline", nl);
    kv(out, "BOM", f.bom ? bom_spaced(*f.bom) : "-");
    kv(out, "Binary", f.binary ? "true" : "false");
    kv(out, "Valid UTF8", f.valid_utf8 ? "true" : "false");
    if (f.report_controls) {
        out << "Control chars: " << f.control_character_count << '\n';
    }
}

}  // namespace

void write_error_envelope(std::ostream& out, std::string_view command, std::string_view code,
                          std::string_view message) {
    dump(out, envelope(command, false, nullptr, ErrorInfo{std::string(code), std::string(message)}));
}

void write_report(std::ostream& out, std::ostream& err, const Report& report, const RenderOptions& opts) {
    if (opts.json) {
        nlohmann::json result = nullptr;
        if (!report.error || !report.files.empty()) {
            nlohmann::json files = nlohmann::json::array();
            for (const auto& f : report.files) {
                if (report.command == "convert") {
                    files.push_back(convert_file_json(f));
                } else if (report.command == "newline") {
                    files.push_back(newline_file_json(f));
                } else {
                    files.push_back(inspect_file_json(f));
                }
            }
            if (report.command == "convert" || report.command == "newline") {
                result = nlohmann::json{{"dry_run", report.dry_run}, {"files", std::move(files)}};
            } else if (report.command == "find") {
                result = nlohmann::json{{"not", report.not_encoding.value_or("utf-8")},
                                        {"match_count", report.match_count},
                                        {"files", std::move(files)}};
            } else {
                result = nlohmann::json{{"files", std::move(files)}};
            }
            if (report.exclude) {
                result["exclude"] = *report.exclude;
            }
        }
        dump(out, envelope(report.command, report.exit_code == 0, result, report.error));
        return;
    }

    if (report.emit_filter_stdout) {
#ifdef _WIN32
        _setmode(_fileno(stdout), _O_BINARY);
#endif
        if (!report.filter_stdout.empty()) {
            out.write(reinterpret_cast<const char*>(report.filter_stdout.data()),
                      static_cast<std::streamsize>(report.filter_stdout.size()));
        }
        out.flush();
        if (opts.verbose > 0 && !report.files.empty()) {
            const auto& f = report.files.front();
            if (report.command == "convert") {
                const std::string from = f.encoding_from.value_or("-");
                const std::string to = f.encoding_to.value_or("-");
                if (f.changed) {
                    err << "converted " << f.path << " : " << from << " -> " << to << '\n';
                } else {
                    err << "unchanged " << f.path << " (already " << to << ")\n";
                }
            } else if (report.command == "newline") {
                const std::string from = f.newline_from.value_or("-");
                const std::string to = f.newline_to.value_or("-");
                if (f.changed) {
                    err << "rewrote newlines " << f.path << " : " << from << " -> " << to << '\n';
                } else {
                    err << "unchanged " << f.path << " (already " << to << ")\n";
                }
            }
        }
        return;
    }

    if (report.error && report.files.empty()) {
        err << "encx: " << report.error->message << '\n';
        return;
    }

    const bool color = color_on(opts);
    bool first = true;
    for (const auto& f : report.files) {
        if (!f.ok) {
            if (f.error) {
                err << "encx: " << f.error->message << '\n';
            }
            continue;
        }
        if (report.command == "inspect") {
            if (opts.quiet) {
                out << f.path << ' ' << (f.encoding ? *f.encoding : "-") << ' ' << f.newline << '\n';
            } else {
                if (!first) {
                    out << '\n';
                }
                first = false;
                write_human_inspect(out, f, color);
            }
            if (opts.verbose > 0 && f.size) {
                err << "size=" << *f.size << " path=" << f.path << '\n';
            }
            continue;
        }

        if (report.command == "find") {
            if (opts.quiet) {
                out << f.path << '\n';
            } else {
                out << f.path << ' ' << (f.encoding ? *f.encoding : "-") << '\n';
            }
            if (opts.verbose > 0 && f.size) {
                err << "size=" << *f.size << " path=" << f.path << '\n';
            }
            continue;
        }

        if (report.command == "convert") {
            if (!f.changed && opts.quiet) {
                continue;
            }
            const std::string from = f.encoding_from.value_or("-");
            const std::string to = f.encoding_to.value_or("-");
            if (f.changed) {
                out << (report.dry_run ? "would convert " : "converted ") << f.path << " : " << from << " -> " << to
                    << '\n';
            } else if (!opts.quiet) {
                out << "unchanged " << f.path << " (already " << to << ")\n";
            }
            continue;
        }

        if (report.command == "newline") {
            if (!f.changed && opts.quiet) {
                continue;
            }
            const std::string from = f.newline_from.value_or("-");
            const std::string to = f.newline_to.value_or("-");
            if (f.changed) {
                out << (report.dry_run ? "would rewrite newlines " : "rewrote newlines ") << f.path << " : " << from
                    << " -> " << to << '\n';
            } else if (!opts.quiet) {
                out << "unchanged " << f.path << " (already " << to << ")\n";
            }
        }
    }
}

}  // namespace encx::output
