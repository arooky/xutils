#pragma once

#include <filesystem>
#include <string>
#include <string_view>

namespace watchfile::core {

std::filesystem::path utf8_to_path(std::string_view utf8);
std::string path_to_utf8(const std::filesystem::path& p);

#ifdef _WIN32
std::wstring utf8_to_wide(std::string_view s);
std::string wide_to_utf8(std::wstring_view s);
#endif

}  // namespace watchfile::core
