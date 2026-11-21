#pragma once

#include <filesystem>
#include <string>
#include <string_view>

#ifdef _WIN32
#include <cstdio>
#include <memory>
#endif

namespace watchfile::core {

std::filesystem::path utf8_to_path(std::string_view utf8);
std::string path_to_utf8(const std::filesystem::path& p);

#ifdef _WIN32
std::wstring utf8_to_wide(std::string_view s);
std::string wide_to_utf8(std::wstring_view s);
std::unique_ptr<std::FILE, decltype(&std::fclose)> open_shared_binary_read(const std::filesystem::path& path);
#endif

}  // namespace watchfile::core
