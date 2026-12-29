add_executable(encx_tests
  test_main.cpp
  test_path_list.cpp
  test_encoding.cpp
  test_glob.cpp
  test_cli.cpp
  test_close_failure.cpp
  test_fsx.cpp
  test_pwsh_completion.cpp
)
target_link_libraries(encx_tests PRIVATE encx_core encx_output doctest::doctest)
file(REAL_PATH "${CMAKE_CURRENT_SOURCE_DIR}/../../.." ENCX_REPO_ROOT)
target_compile_definitions(encx_tests PRIVATE
  ENCX_EXECUTABLE="$<TARGET_FILE:encx>"
  ENCX_REPO_ROOT="${ENCX_REPO_ROOT}"
)
add_dependencies(encx_tests encx)
add_test(NAME encx_tests COMMAND encx_tests)
set_tests_properties(encx_tests PROPERTIES WORKING_DIRECTORY "$<TARGET_FILE_DIR:encx>")

add_executable(encx_atomic_failure_tests test_main.cpp test_atomic_failures.cpp ../../apps/encx/src/cli/execute.cpp)
target_link_libraries(encx_atomic_failure_tests PRIVATE encx_core doctest::doctest)
add_test(NAME encx_atomic_failure_tests COMMAND encx_atomic_failure_tests)

# --wrap 仅用于 Linux 回归，在实际 open 前确定性替换为 FIFO。
if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
  add_executable(encx_read_race_tests test_read_race.cpp)
  target_link_libraries(encx_read_race_tests PRIVATE encx_core)
  target_link_options(encx_read_race_tests PRIVATE "-Wl,--wrap=open" "-Wl,--wrap=__open_2")
  add_test(NAME encx_read_race_tests COMMAND encx_read_race_tests)
  set_tests_properties(encx_read_race_tests PROPERTIES TIMEOUT 10)
endif()

find_package(Python3 COMPONENTS Interpreter REQUIRED)
add_test(NAME encx_files0 COMMAND "${Python3_EXECUTABLE}" -X utf8
  "${CMAKE_CURRENT_SOURCE_DIR}/files0.py" "$<TARGET_FILE:encx>")
set_tests_properties(encx_files0 PROPERTIES TIMEOUT 90)

add_test(NAME encx_backup_plan COMMAND "${Python3_EXECUTABLE}" -X utf8
  "${CMAKE_CURRENT_SOURCE_DIR}/backup-plan.py" "$<TARGET_FILE:encx>")
set_tests_properties(encx_backup_plan PROPERTIES TIMEOUT 90)
