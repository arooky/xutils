add_executable(xutils_sanitizer_control control.cpp)
foreach(mode IN ITEMS clean asan ubsan)
  add_test(NAME sanitizer_${mode} COMMAND "${CMAKE_COMMAND}"
    "-DPROBE=$<TARGET_FILE:xutils_sanitizer_control>" "-DMODE=${mode}"
    -P "${CMAKE_CURRENT_SOURCE_DIR}/verify.cmake")
endforeach()
