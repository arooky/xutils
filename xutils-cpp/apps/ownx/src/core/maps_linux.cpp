#include "snapshot.hpp"
#include "exit_codes.hpp"

#include <cerrno>
#include <sstream>

#if defined(__linux__)
#include <fcntl.h>
#include <unistd.h>

namespace ownx::core {
namespace {
struct ProcFd {
    int fd;
    explicit ProcFd(int value) : fd(value) {}
    ProcFd(const ProcFd&) = delete;
    ProcFd& operator=(const ProcFd&) = delete;
    ~ProcFd() { if (fd >= 0) close(fd); }
};

MapsStatus proc_error(int error) {
    if (error == EACCES || error == EPERM) return MapsStatus::Denied;
    if (error == ENOENT || error == ESRCH) return MapsStatus::Exited;
    return MapsStatus::IoError;
}

MapsStatus read_at(int dir, const char* name, std::string& text) {
    ProcFd file(openat(dir, name, O_RDONLY | O_CLOEXEC));
    if (file.fd < 0) return proc_error(errno);
    char buf[8192];
    for (;;) {
        const auto count = read(file.fd, buf, sizeof(buf));
        if (count < 0) {
            if (errno == EINTR) continue;
            return proc_error(errno);
        }
        if (count == 0) return MapsStatus::Ok;
        text.append(buf, static_cast<std::size_t>(count));
    }
}

MapsStatus identity(int dir, std::uint32_t pid, std::string& start_time) {
    std::string text;
    const auto status = read_at(dir, "stat", text);
    if (status != MapsStatus::Ok) return status;
    const auto close = text.rfind(") ");
    if (!text.starts_with(std::to_string(pid) + " (") || close == std::string::npos)
        return MapsStatus::IoError;
    std::istringstream fields(text.substr(close + 2));
    std::string state, field;
    if (!(fields >> state) || state.size() != 1) return MapsStatus::IoError;
    if (state == "Z" || state == "X" || state == "x") return MapsStatus::Exited;
    // state 为第 3 字段；starttime 为第 22 字段，comm 可以含空格和右括号。
    for (int i = 4; i <= 22; ++i) if (!(fields >> field)) return MapsStatus::IoError;
    if (field.empty() || field.find_first_not_of("0123456789") != std::string::npos)
        return MapsStatus::IoError;
    start_time = field;
    return MapsStatus::Ok;
}
}

MapsSnapshot take_maps_snapshot_at(std::uint32_t pid, const std::string& proc_root) {
    MapsSnapshot snapshot;
    snapshot.platform = "linux";
    snapshot.pid = pid;
    auto fail = [&](MapsStatus status) {
        snapshot.ok = false;
        snapshot.maps.clear();
        snapshot.error_code = status == MapsStatus::Denied ? "permission_denied" :
                              status == MapsStatus::Exited ? "not_found" : "io_error";
        snapshot.exit_code = status == MapsStatus::Denied ? kExitPermission :
                             status == MapsStatus::Exited ? kExitNotFound : kExitNo;
        snapshot.error_message = status == MapsStatus::Exited ? "找不到进程 " + std::to_string(pid) :
                                 status == MapsStatus::Denied ? "无法读取该进程的文件映射" :
                                 "读取该进程的文件映射失败";
        return snapshot;
    };
    // 固定 proc inode；随后不再按数字 PID 重新打开进程。
    ProcFd dir(open((proc_root + "/" + std::to_string(pid)).c_str(), O_RDONLY | O_DIRECTORY | O_CLOEXEC));
    if (dir.fd < 0) return fail(proc_error(errno));
    std::string before, after;
    auto status = identity(dir.fd, pid, before);
    if (status != MapsStatus::Ok) return fail(status);
    status = read_at(dir.fd, "comm", snapshot.name);
    if (status != MapsStatus::Ok) return fail(status);
    if (!snapshot.name.empty() && snapshot.name.back() == '\n') snapshot.name.pop_back();
    std::string maps;
    status = read_at(dir.fd, "maps", maps);
    if (status != MapsStatus::Ok) {
        // maps 消失并不单独证明进程退出；用同一目录的 stat 确认。
        const auto alive = identity(dir.fd, pid, after);
        if (alive == MapsStatus::Exited) return fail(alive);
        return fail(status == MapsStatus::Exited ? MapsStatus::IoError : status);
    }
    std::istringstream input(maps);
    auto parsed = read_mapping_stream(input);
    if (parsed.status != MapsStatus::Ok) return fail(parsed.status);
    status = identity(dir.fd, pid, after);
    if (status != MapsStatus::Ok) return fail(status);
    if (before != after) return fail(MapsStatus::Exited);
    snapshot.maps = std::move(parsed.maps);
    snapshot.ok = true;
    return snapshot;
}

MapsSnapshot take_maps_snapshot(std::uint32_t pid) { return take_maps_snapshot_at(pid, "/proc"); }
}  // namespace ownx::core
#else
namespace ownx::core {
MapsSnapshot take_maps_snapshot(std::uint32_t pid) {
    MapsSnapshot snapshot;
    snapshot.pid = pid;
    snapshot.platform = "unknown";
    snapshot.error_code = "unsupported_platform";
    snapshot.error_message = "ownx maps 仅支持 Windows 与 Linux";
    snapshot.exit_code = kExitInvalid;
    return snapshot;
}
}
#endif
