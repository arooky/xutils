#pragma once

namespace ownx::core {

// 同一查询可遇到多种限制，只报告最能解释结果的主因，不保存受限对象身份。
enum class Gap { None, PartialRead, Permission, Timeout, Owner };

inline void note_gap(Gap& current, Gap next) {
    if (next > current) current = next;
}

}  // namespace ownx::core
