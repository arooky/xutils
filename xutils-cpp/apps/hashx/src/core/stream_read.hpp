#pragma once

#include <istream>
#include <functional>
#include <string>

namespace hashx::core {

struct StreamRead {
    bool ok = false;
    std::string bytes;
};

// 读到干净 EOF 才成功。badbit，或尚未 EOF 就失败时丢弃已读字节，避免把前缀解析当成功。
StreamRead read_stream_fully(std::istream& in);

// Windows 上先把 stdin 设为二进制模式，再读到 EOF。
StreamRead read_stdin_fully();

// 逐条读取，terminated表示该条由分隔符结束。回调返回false可停止；I/O失败返回false。
bool read_stream_records(std::istream& in, char delimiter,
                         const std::function<bool(std::string_view, bool)>& consume);
bool read_stdin_records(char delimiter, const std::function<bool(std::string_view, bool)>& consume);

}  // namespace hashx::core
