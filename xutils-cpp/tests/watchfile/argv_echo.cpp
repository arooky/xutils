// 真实 argv 回显夹具。不创建子进程，不走 shell。
// dump <outfile>：把收到的全部 argv 写成「个数 + 每参数一行小写 hex」。
// exit <code>：立刻以该码退出。
// signal-exit <code>：Linux 上在有限时间内只向父进程发 SIGUSR1，然后以该码退出。

#include <cstdlib>
#include <cstring>
#include <fstream>

#ifndef _WIN32
#include <csignal>
#include <ctime>
#include <unistd.h>
#endif

namespace {

bool parse_code(const char* text, int& code) {
    if (text == nullptr || text[0] == '\0') {
        return false;
    }
    char* end = nullptr;
    const long value = std::strtol(text, &end, 10);
    if (end == text || *end != '\0' || value < 0 || value > 255) {
        return false;
    }
    code = static_cast<int>(value);
    return true;
}

void write_hex_line(std::ofstream& file, const char* text) {
    if (text == nullptr) {
        text = "";
    }
    static constexpr char kHex[] = "0123456789abcdef";
    for (const auto* p = reinterpret_cast<const unsigned char*>(text); *p != 0; ++p) {
        file.put(kHex[*p >> 4]);
        file.put(kHex[*p & 0x0f]);
    }
    file.put('\n');
}

int dump_argv(int argc, char** argv) {
    if (argc < 3 || argv[2] == nullptr || argv[2][0] == '\0') {
        return 2;
    }
    std::ofstream file(argv[2], std::ios::binary);
    if (!file) {
        return 2;
    }
    file << argc << '\n';
    for (int i = 0; i < argc; ++i) {
        write_hex_line(file, argv[i]);
    }
    file.flush();
    if (!file) {
        return 2;
    }
    return 0;
}

#ifndef _WIN32
void signal_parent_then_exit(int code) {
    const pid_t parent = ::getppid();
    if (parent > 1) {
        for (int i = 0; i < 40; ++i) {
            if (::kill(parent, SIGUSR1) != 0) {
                break;
            }
            timespec delay{};
            delay.tv_nsec = 8L * 1000L * 1000L;
            ::nanosleep(&delay, nullptr);
        }
    }
    std::_Exit(code);
}
#endif

}  // namespace

int main(int argc, char** argv) {
    if (argc >= 2 && std::strcmp(argv[1], "exit") == 0) {
        int code = 0;
        if (!parse_code(argc >= 3 ? argv[2] : nullptr, code)) {
            return 2;
        }
        std::_Exit(code);
    }
    if (argc >= 2 && std::strcmp(argv[1], "signal-exit") == 0) {
        int code = 0;
        if (!parse_code(argc >= 3 ? argv[2] : nullptr, code)) {
            return 2;
        }
#ifndef _WIN32
        signal_parent_then_exit(code);
#else
        std::_Exit(code);
#endif
    }
    if (argc >= 2 && std::strcmp(argv[1], "dump") == 0) {
        return dump_argv(argc, argv);
    }
    return 2;
}
