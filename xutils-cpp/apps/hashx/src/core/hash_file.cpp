#include "hash_file.hpp"

#include "digest.hpp"
#include "fsx.hpp"

#include <fstream>
#include <iostream>

#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

namespace hashx::core {

const char* kind_error_code(int exit_code) noexcept {
    switch (exit_code) {
        case kExitInvalid:
            return "is_directory";
        case kExitNotFound:
            return "not_found";
        case kExitPermission:
            return "permission_denied";
        case kExitNo:
            return "io_error";
        default:
            return "io_error";
    }
}

namespace {

FileHash fail(std::string_view path, int exit_code, std::string_view code, std::string_view message) {
    FileHash h;
    h.path = std::string(path);
    h.ok = false;
    h.exit_code = exit_code;
    h.error_code = std::string(code);
    h.error_message = std::string(message);
    return h;
}

FileHash from_stream(std::istream& in, std::string_view path, Algorithm algorithm, const ByteProgress& progress) {
    auto d = digest_stream(in, algorithm, progress);
    if (!d.ok) {
        return fail(path, kExitNo, "io_error", d.error_message);
    }
    FileHash h;
    h.path = std::string(path);
    h.size = d.bytes;
    h.hash = d.hex;
    h.ok = true;
    h.exit_code = kExitOk;
    return h;
}

}  // namespace

FileHash hash_file_path(std::string_view utf8_path, Algorithm algorithm, const ByteProgress& progress) {
    const auto info = inspect_path(utf8_path);
    if (info.kind == PathKind::Empty || info.kind == PathKind::NotRegular) {
        return fail(utf8_path, kExitInvalid, "invalid_input", info.message);
    }
    if (info.kind == PathKind::Directory) {
        return fail(utf8_path, kExitInvalid, "is_directory", info.message);
    }
    if (info.kind == PathKind::Missing) {
        return fail(utf8_path, kExitNotFound, "not_found", info.message);
    }
    if (info.kind == PathKind::Permission) {
        return fail(utf8_path, kExitPermission, "permission_denied", info.message);
    }

    std::ifstream in;
#ifdef _WIN32
    in.open(info.native.wstring(), std::ios::binary);
#else
    in.open(info.native, std::ios::binary);
#endif
    if (!in) {
        return fail(utf8_path, kExitPermission, "permission_denied", "无法读取：" + std::string(utf8_path));
    }
    return from_stream(in, utf8_path, algorithm, progress);
}

FileHash hash_stdin(Algorithm algorithm, const ByteProgress& progress) {
#ifdef _WIN32
    _setmode(_fileno(stdin), _O_BINARY);
#endif
    return from_stream(std::cin, "-", algorithm, progress);
}

}  // namespace hashx::core
