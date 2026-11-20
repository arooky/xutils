#pragma once

#include <cstdint>
#include <istream>
#include <string>
#include <string_view>
#include <vector>

namespace ownx::core {

struct MappingRecord {
    std::string path;
    std::uint64_t start = 0;
    std::uint64_t end = 0;
    bool deleted = false;
};

enum class MapsStatus { Ok, Denied, Exited, IoError };
struct MapsData {
    MapsStatus status = MapsStatus::Ok;
    std::vector<MappingRecord> maps;
};

// 固定字段严格解析；路径不 trim、不反解 proc 的字面 \\012。
bool parse_mapping_line(std::string_view line, MappingRecord& record, bool& keep);
MapsData read_mapping_stream(std::istream& input);
std::string mapping_address(std::uint64_t value);
std::string escape_mapping_text(std::string_view text);
void sort_mappings(std::vector<MappingRecord>& maps);

// Windows 区域遍历的窄测试缝；生产与错误路径测试共用此推进/失败逻辑。
enum class RegionStatus { Region, End, Denied, Exited, IoError };
enum class NameStatus { Named, Unnamed, Vanished, Denied, Exited, IoError };
struct MappingRegion {
    std::uint64_t start = 0;
    std::uint64_t size = 0;
    bool file_candidate = false;
};

template <typename Query, typename Name>
MapsData scan_mapping_regions(std::uint64_t limit, Query query, Name name) {
    MapsData result;
    std::uint64_t cursor = 0;
    auto fail = [&](MapsStatus status) {
        result.status = status;
        result.maps.clear();
        return result;
    };
    while (cursor < limit) {
        MappingRegion region;
        const auto status = query(cursor, region);
        if (status == RegionStatus::End) {
            // 平台适配层仅在确认目标地址上限时返回 End。
            return result;
        }
        if (status != RegionStatus::Region) {
            return fail(status == RegionStatus::Denied ? MapsStatus::Denied :
                        status == RegionStatus::Exited ? MapsStatus::Exited : MapsStatus::IoError);
        }
        if (region.start > cursor || region.size == 0 ||
            region.size > UINT64_MAX - region.start) {
            return fail(MapsStatus::IoError);
        }
        const auto next = region.start + region.size;
        if (next <= cursor) {
            return fail(MapsStatus::IoError);
        }
        if (region.file_candidate) {
            std::string path;
            const auto named = name(region, path);
            if (named == NameStatus::Named) {
                if (path.empty()) return fail(MapsStatus::IoError);
                result.maps.push_back({std::move(path), region.start, next, false});
            } else if (named != NameStatus::Unnamed && named != NameStatus::Vanished) {
                return fail(named == NameStatus::Denied ? MapsStatus::Denied :
                            named == NameStatus::Exited ? MapsStatus::Exited : MapsStatus::IoError);
            }
        }
        cursor = next;
    }
    sort_mappings(result.maps);
    return result;
}

}  // namespace ownx::core
