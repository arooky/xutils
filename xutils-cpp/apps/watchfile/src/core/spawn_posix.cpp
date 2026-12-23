#ifndef _GNU_SOURCE
#define _GNU_SOURCE
#endif

#include "spawn.hpp"

#include <fcntl.h>
#include <sys/wait.h>
#include <unistd.h>

#include <cerrno>
#include <cstring>
#include <string>
#include <vector>

namespace watchfile::core {
namespace {

void close_fd(int& fd) {
    if (fd >= 0) {
        ::close(fd);
        fd = -1;
    }
}

// 读满或遇到 EOF。EINTR 重试，不把被打断的读当成启动结果。
ssize_t read_exec_pipe(int fd, void* data, std::size_t n) {
    auto* p = static_cast<char*>(data);
    std::size_t got = 0;
    while (got < n) {
        const ssize_t r = ::read(fd, p + got, n - got);
        if (r < 0) {
            if (errno == EINTR) {
                continue;
            }
            return -1;
        }
        if (r == 0) {
            break;
        }
        got += static_cast<std::size_t>(r);
    }
    return static_cast<ssize_t>(got);
}

// 只等待 pid 这个子进程。拿到它的状态才返回 true。
bool wait_child(pid_t pid, int& status) {
    for (;;) {
        const pid_t got = ::waitpid(pid, &status, 0);
        if (got == pid) {
            return true;
        }
        if (got < 0 && errno == EINTR) {
            continue;
        }
        return false;
    }
}

std::vector<std::string> snapshot_environ() {
    std::vector<std::string> env;
    if (environ == nullptr) {
        return env;
    }
    for (char** it = environ; *it != nullptr; ++it) {
        env.emplace_back(*it);
    }
    return env;
}

std::string default_path() {
    const std::size_t needed = ::confstr(_CS_PATH, nullptr, 0);
    if (needed <= 1) {
        return "/bin:/usr/bin";
    }
    std::string path(needed, '\0');
    const std::size_t wrote = ::confstr(_CS_PATH, path.data(), path.size());
    if (wrote == 0) {
        return "/bin:/usr/bin";
    }
    const auto end = path.find('\0');
    if (end != std::string::npos) {
        path.resize(end);
    }
    return path;
}

// 含 '/' 时原样执行。否则按 fork 前拍下的 PATH 列出候选，空段表示当前目录。
std::vector<std::string> candidate_paths(const std::string& file, const std::vector<std::string>& env) {
    std::vector<std::string> out;
    if (file.find('/') != std::string::npos) {
        out.push_back(file);
        return out;
    }
    std::string path;
    bool have_path = false;
    for (const auto& entry : env) {
        if (entry.rfind("PATH=", 0) == 0) {
            path = entry.substr(5);
            have_path = true;
            break;
        }
    }
    if (!have_path) {
        path = default_path();
    }
    std::size_t start = 0;
    while (start <= path.size()) {
        const auto pos = path.find(':', start);
        const auto end = pos == std::string::npos ? path.size() : pos;
        const auto dir = path.substr(start, end - start);
        if (dir.empty()) {
            out.push_back(file);
        } else {
            std::string full = dir;
            if (full.back() != '/') {
                full.push_back('/');
            }
            full += file;
            out.push_back(std::move(full));
        }
        if (pos == std::string::npos) {
            break;
        }
        start = pos + 1;
        if (start == path.size()) {
            out.push_back(file);
            break;
        }
    }
    if (out.empty()) {
        out.push_back(file);
    }
    return out;
}

std::vector<char*> c_strings(std::vector<std::string>& values, bool null_terminate) {
    std::vector<char*> ptrs;
    ptrs.reserve(values.size() + (null_terminate ? 1 : 0));
    for (auto& value : values) {
        ptrs.push_back(value.data());
    }
    if (null_terminate) {
        ptrs.push_back(nullptr);
    }
    return ptrs;
}

// 每个候选一份 {"/bin/sh", 候选路径, 原 argv[1]...}。glibc execvp 在 ENOEXEC 时丢掉 argv[0]，改用该路径当脚本名。
std::vector<std::vector<char*>> shell_argvs(std::string& shell, std::vector<std::string>& candidates,
                                            const std::vector<char*>& arg_ptrs) {
    std::vector<std::vector<char*>> rows;
    rows.reserve(candidates.size());
    for (auto& candidate : candidates) {
        std::vector<char*> row;
        row.reserve(arg_ptrs.size() + 1);
        row.push_back(shell.data());
        row.push_back(candidate.data());
        for (std::size_t i = 1; i < arg_ptrs.size(); ++i) {
            row.push_back(arg_ptrs[i]);
        }
        if (row.back() != nullptr) {
            row.push_back(nullptr);
        }
        rows.push_back(std::move(row));
    }
    return rows;
}

// exec 失败时把 errno 写入管道。只使用 write / _exit。
void write_errno_and_exit(int fd, int exec_errno) {
    const auto* bytes = reinterpret_cast<const char*>(&exec_errno);
    std::size_t left = sizeof(exec_errno);
    while (left > 0) {
        const ssize_t wrote = ::write(fd, bytes, left);
        if (wrote < 0) {
            if (errno == EINTR) {
                continue;
            }
            break;
        }
        if (wrote == 0) {
            break;
        }
        bytes += wrote;
        left -= static_cast<std::size_t>(wrote);
    }
    _exit(127);
}

// 只在 fork 后的子进程调用。若调用者关闭了 stderr，2 号描述符可能已被监视器复用，
// 不能用 dup2 清除内部描述符的 CLOEXEC 并将其交给命令。
void redirect_stdout(int error_pipe) {
    int dest = STDERR_FILENO;
    const int flags = ::fcntl(dest, F_GETFD);
    if (flags < 0 || (flags & FD_CLOEXEC)) {
        dest = ::open("/dev/null", O_WRONLY);
        if (dest < 0) {
            write_errno_and_exit(error_pipe, errno);
        }
    }
    while (::dup2(dest, STDOUT_FILENO) < 0) {
        if (errno != EINTR) {
            write_errno_and_exit(error_pipe, errno);
        }
    }
    if (dest != STDOUT_FILENO && dest != STDERR_FILENO) {
        ::close(dest);
    }
}

}  // namespace

std::string format_command(const std::vector<std::string>& argv) {
    std::string s;
    for (std::size_t i = 0; i < argv.size(); ++i) {
        if (i > 0) {
            s.push_back(' ');
        }
        if (argv[i].find_first_of(" \t\"") != std::string::npos || argv[i].empty()) {
            s.push_back('"');
            s += argv[i];
            s.push_back('"');
        } else {
            s += argv[i];
        }
    }
    return s;
}

SpawnResult run_command(const std::vector<std::string>& argv, SpawnOptions options) {
    SpawnResult r;
    if (argv.empty()) {
        r.not_found = true;
        r.error = "命令为空";
        return r;
    }
    // execvp 对空文件名直接 ENOENT，不搜索 PATH。
    if (argv[0].empty()) {
        r.not_found = true;
        r.error = "找不到命令：" + argv[0];
        return r;
    }

    // argv、envp、PATH 候选与 ENOEXEC 用的 /bin/sh argv 都在 fork 前备好。
    std::vector<std::string> arg_storage = argv;
    std::vector<std::string> env_storage = snapshot_environ();
    std::vector<std::string> candidates = candidate_paths(arg_storage[0], env_storage);
    const std::vector<char*> arg_ptrs = c_strings(arg_storage, true);
    const std::vector<char*> env_ptrs = c_strings(env_storage, true);
    const std::vector<char*> cand_ptrs = c_strings(candidates, false);
    std::string shell_storage = "/bin/sh";
    std::vector<std::vector<char*>> shell_rows = shell_argvs(shell_storage, candidates, arg_ptrs);
    std::vector<char**> shell_ptr_storage;
    shell_ptr_storage.reserve(shell_rows.size());
    for (auto& row : shell_rows) {
        shell_ptr_storage.push_back(row.data());
    }
    char* const* const arg_argv = arg_ptrs.data();
    char* const* const env_envp = env_ptrs.data();
    char* const* const cand = cand_ptrs.data();
    char** const* const shell_list = shell_ptr_storage.data();
    char* const sh_path = shell_storage.data();
    const std::size_t cand_n = cand_ptrs.size();

    int pipefd[2] = {-1, -1};
    if (::pipe2(pipefd, O_CLOEXEC) != 0) {
        r.error = "无法启动命令：" + argv[0];
        return r;
    }

    if (options.stopping()) {
        close_fd(pipefd[0]);
        close_fd(pipefd[1]);
        r.stopped = true;
        return r;
    }
    const pid_t pid = ::fork();
    if (pid < 0) {
        close_fd(pipefd[0]);
        close_fd(pipefd[1]);
        r.error = "fork 失败";
        return r;
    }
    if (pid == 0) {
        if (pipefd[0] >= 0) {
            ::close(pipefd[0]);
        }
        // 仅改子进程。重定向失败与 exec 失败共用 CLOEXEC 管道。
        if (options.stdout_to_stderr) {
            redirect_stdout(pipefd[1]);
        }
        int remembered = ENOENT;
        int saw_eacces = 0;
        int stop = 0;
        for (std::size_t i = 0; i < cand_n; ++i) {
            ::execve(cand[i], arg_argv, env_envp);
            int err = errno;
            if (err == ENOEXEC) {
                ::execve(sh_path, shell_list[i], env_envp);
                err = errno;
            }
            if (err == EACCES) {
                saw_eacces = 1;
                continue;
            }
            if (err == ENOENT || err == ENOTDIR || err == ENODEV || err == ESTALE || err == ETIMEDOUT) {
                remembered = err;
                continue;
            }
            remembered = err;
            stop = 1;
            break;
        }
        if (!stop && saw_eacces) {
            remembered = EACCES;
        }
        write_errno_and_exit(pipefd[1], remembered);
    }

    close_fd(pipefd[1]);
    int exec_errno = 0;
    const ssize_t n = read_exec_pipe(pipefd[0], &exec_errno, sizeof(exec_errno));
    close_fd(pipefd[0]);

    if (n < 0 || (n > 0 && static_cast<std::size_t>(n) != sizeof(exec_errno))) {
        int ignored = 0;
        (void)wait_child(pid, ignored);
        r.error = "无法启动命令：" + argv[0];
        return r;
    }
    if (n > 0) {
        int ignored = 0;
        (void)wait_child(pid, ignored);
        if (exec_errno == ENOENT) {
            r.not_found = true;
            r.error = "找不到命令：" + argv[0];
            return r;
        }
        r.error = "无法启动命令：" + argv[0];
        return r;
    }

    int status = 0;
    if (!wait_child(pid, status)) {
        r.error = "无法取得命令退出状态：" + argv[0];
        return r;
    }
    if (WIFEXITED(status)) {
        r.started = true;
        r.exit_code = WEXITSTATUS(status);
        return r;
    }
    r.started = true;
    r.exit_code = 1;
    return r;
}

}  // namespace watchfile::core
