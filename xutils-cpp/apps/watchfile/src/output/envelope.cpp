#ifdef _MSC_VER
#define _CRT_SECURE_NO_WARNINGS
#endif
#include "envelope.hpp"
#include "../../../../libs/display_field.hpp"

#include "core/fsx.hpp"
#include "version.hpp"

#include <nlohmann/json.hpp>

#ifdef _WIN32
#include <io.h>
#else
#include <unistd.h>
#endif

#include <chrono>
#include <cstdlib>
#include <cstdio>
#include <ctime>
#include <iomanip>
#include <iostream>
#include <sstream>

namespace watchfile::output {
namespace {

nlohmann::ordered_json error_json(const ErrorInfo& e) {
    return nlohmann::ordered_json{{"code", e.code}, {"message", e.message}};
}

nlohmann::ordered_json envelope(bool ok, const nlohmann::ordered_json& result, const std::optional<ErrorInfo>& err) {
    nlohmann::ordered_json body;
    body["tool"] = watchfile::kToolName;
    body["version"] = watchfile::kToolVersion;
    body["command"] = "watchfile";
    body["ok"] = ok;
    body["result"] = result;
    if (err) {
        body["error"] = error_json(*err);
    } else {
        body["error"] = nullptr;
    }
    return body;
}

void dump(std::ostream& out, const nlohmann::ordered_json& body) {
    out << body.dump() << '\n';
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

const char* kind_color(core::EventKind k) {
    switch (k) {
        case core::EventKind::Created:
            return "\x1b[32m";
        case core::EventKind::Deleted:
            return "\x1b[31m";
        case core::EventKind::Modified:
            return "\x1b[33m";
        case core::EventKind::Renamed:
            return "\x1b[36m";
        case core::EventKind::Overflow:
            return "\x1b[35m";
        case core::EventKind::Mixed:
            return "\x1b[34m";
    }
    return "";
}

nlohmann::ordered_json result_json(const EventResult& ev) {
    nlohmann::ordered_json j;
    j["time"] = ev.time;
    j["kind"] = core::kind_name(ev.kind);
    j["path"] = ev.path;
    j["old_path"] = ev.old_path ? nlohmann::json(*ev.old_path) : nlohmann::json(nullptr);
    j["count"] = ev.count;
    j["overflowed"] = ev.overflowed;
    j["backend"] = ev.backend;
    if (ev.include_hash) {
        j["hash"] = ev.hash ? nlohmann::json(*ev.hash) : nlohmann::json(nullptr);
    }
    if (ev.include_diff && ev.has_diff) {
        j["diff"] = ev.diff;
        j["truncated"] = ev.diff_truncated;
    } else if (ev.include_diff && ev.diff_cache_limited) {
        j["diff_cache_limited"] = true;
    }
    j["then_exit_code"] = ev.then_exit_code ? nlohmann::json(*ev.then_exit_code) : nlohmann::json(nullptr);
    return j;
}

std::tm local_tm(std::time_t t) {
    std::tm out{};
#ifdef _WIN32
    localtime_s(&out, &t);
#else
    localtime_r(&t, &out);
#endif
    return out;
}

std::tm utc_tm(std::time_t t) {
    std::tm out{};
#ifdef _WIN32
    gmtime_s(&out, &t);
#else
    gmtime_r(&t, &out);
#endif
    return out;
}

int tz_offset_minutes(std::time_t t) {
    const auto loc = local_tm(t);
    const auto gmt = utc_tm(t);
    const auto to_minutes = [](const std::tm& m) {
        return m.tm_yday * 24 * 60 + m.tm_hour * 60 + m.tm_min;
    };
    int diff = to_minutes(loc) - to_minutes(gmt);
    if (loc.tm_year != gmt.tm_year) {
        diff += (loc.tm_year - gmt.tm_year) * 365 * 24 * 60;
    }
    return diff;
}

}  // namespace

std::string format_rfc3339() {
    using namespace std::chrono;
    const auto now = system_clock::now();
    const auto t = system_clock::to_time_t(now);
    const auto ms = duration_cast<milliseconds>(now.time_since_epoch()) % 1000;
    const auto loc = local_tm(t);
    const int off = tz_offset_minutes(t);
    const char sign = off < 0 ? '-' : '+';
    const int abs_off = off < 0 ? -off : off;
    std::ostringstream oss;
    oss << std::put_time(&loc, "%Y-%m-%dT%H:%M:%S");
    oss << '.' << std::setw(3) << std::setfill('0') << ms.count();
    oss << sign << std::setw(2) << std::setfill('0') << (abs_off / 60) << ':' << std::setw(2) << (abs_off % 60);
    return oss.str();
}

std::string format_human_time() {
    using namespace std::chrono;
    const auto now = system_clock::now();
    const auto t = system_clock::to_time_t(now);
    const auto ms = duration_cast<milliseconds>(now.time_since_epoch()) % 1000;
    const auto loc = local_tm(t);
    std::ostringstream oss;
    oss << std::put_time(&loc, "%H:%M:%S");
    oss << '.' << std::setw(3) << std::setfill('0') << ms.count();
    return oss.str();
}

void write_error_envelope(std::ostream& out, std::string_view code, std::string_view message) {
    // 诊断可能引用参数或系统提供的原始字节。保留错误码，避免在错误通道再次抛出编码异常。
    if (!core::valid_utf8_text(message)) {
        message = "诊断信息含无效 UTF-8，已省略原文";
    }
    dump(out, envelope(false, nlohmann::ordered_json(nullptr), ErrorInfo{std::string(code), std::string(message)}));
}

void write_human_error(std::ostream& err, std::string_view message) {
    err << "watchfile: " << xutils::display_field(message) << '\n';
}

bool write_event(std::ostream& out, std::ostream& err, const EventResult& ev, const RenderOptions& opts) {
    (void)err;
    if (opts.json) {
        const bool then_failed = ev.then_exit_code.has_value() && *ev.then_exit_code != 0;
        std::optional<ErrorInfo> err_info;
        if (then_failed) {
            err_info = ErrorInfo{"then_failed",
                                 "--then 命令退出码 " + std::to_string(*ev.then_exit_code)};
        }
        try {
            dump(out, envelope(!then_failed, result_json(ev), err_info));
        } catch (const nlohmann::ordered_json::type_error&) {
            // dump() 先生成完整字符串，序列化失败时还没有写出半行。
            write_error_envelope(out, "serialization_failed", "无法将监视事件编码为 JSON");
            out.flush();
            return false;
        }
        out.flush();
        return static_cast<bool>(out);
    }
    if (opts.quiet) {
        out << ev.path << '\n';
        out.flush();
        return static_cast<bool>(out);
    }
    out << format_human_time() << "  ";
    const bool color = color_on(opts);
    if (color) {
        out << kind_color(ev.kind) << core::kind_name(ev.kind) << "\x1b[0m";
    } else {
        out << core::kind_name(ev.kind);
    }
    out << "  ";
    if (ev.kind == core::EventKind::Renamed && ev.old_path) {
        out << xutils::display_field(*ev.old_path) << " -> ";
    }
    out << xutils::display_field(ev.path);
    if (ev.include_hash && ev.hash) {
        out << "  hash=" << *ev.hash;
    }
    if (ev.include_diff && !ev.has_diff && ev.diff_cache_limited) {
        out << "  缺少旧快照，未比较（递归缓存曾达上限）";
    }
    if (opts.verbose > 0) {
        out << "  backend=" << ev.backend << " count=" << ev.count;
    }
    out << '\n';
    if (ev.include_diff && ev.has_diff && !ev.diff.empty()) {
        out << ev.diff;
        if (ev.diff.back() != '\n') {
            out << '\n';
        }
        if (ev.diff_truncated) {
            out << "truncated=true\n";
        }
    }
    out.flush();
    return static_cast<bool>(out);
}

bool flush_standard_streams() {
    std::cout.flush();
    const bool out_failed = !std::cout;
    const bool stdout_failed = std::fflush(stdout) == EOF || std::ferror(stdout) != 0 || out_failed;
    std::cerr.flush();
    const bool err_failed = !std::cerr;
    const bool stderr_failed = std::fflush(stderr) == EOF || std::ferror(stderr) != 0 || err_failed;
    return !stdout_failed && !stderr_failed;
}

}  // namespace watchfile::output
