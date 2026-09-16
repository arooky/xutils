#include "watch.hpp"

#include "exit_codes.hpp"

namespace watchfile::core {

OpenWatch open_watch(const WatchConfig&) {
    OpenWatch out;
    out.exit_code = kExitInvalid;
    out.error_code = "unsupported_platform";
    out.error_message = "当前平台不受支持（需要 Windows 或 Linux）";
    return out;
}

}  // namespace watchfile::core
