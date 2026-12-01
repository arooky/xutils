# 负控制须同时匹配错误种类和非零退出，启动失败或任意崩溃都不能证明检测器可用。
execute_process(COMMAND "${CMAKE_COMMAND}" -E env --unset=XUTILS_UBSAN_REPORT
  "ASAN_OPTIONS=halt_on_error=1" "UBSAN_OPTIONS=halt_on_error=1"
  "${PROBE}" "${MODE}" RESULT_VARIABLE code OUTPUT_VARIABLE out ERROR_VARIABLE err TIMEOUT 30)
message(STATUS "${MODE}: exit=${code}\n${out}${err}")
if(MODE STREQUAL "clean")
  if(NOT code STREQUAL "0" OR NOT err STREQUAL "")
    message(FATAL_ERROR "正常对照失败")
  endif()
elseif(NOT code MATCHES "^[1-9][0-9]*$")
  message(FATAL_ERROR "缺少检测器非零退出")
elseif(MODE STREQUAL "asan" AND NOT err MATCHES "AddressSanitizer: heap-buffer-overflow")
  message(FATAL_ERROR "未得到预期的 ASan 堆边界报告")
elseif(MODE STREQUAL "ubsan" AND NOT err MATCHES "runtime error: signed integer overflow")
  message(FATAL_ERROR "未得到预期的 UBSan 整数溢出报告")
endif()
