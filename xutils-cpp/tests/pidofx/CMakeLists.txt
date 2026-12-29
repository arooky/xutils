add_executable(pidofx_tests
  test_main.cpp
  test_snapshot.cpp
  test_match.cpp
  test_started.cpp
  test_memory.cpp
  test_cli.cpp
  test_output_failure.cpp
  ../../apps/pidofx/src/cli/run.cpp
  ../../apps/pidofx/src/cli/execute.cpp
)
target_link_libraries(pidofx_tests PRIVATE pidofx_core pidofx_output doctest::doctest CLI11::CLI11)
file(REAL_PATH "${CMAKE_CURRENT_SOURCE_DIR}/../../.." PIDOFX_REPO_ROOT)
target_compile_definitions(pidofx_tests PRIVATE
  PIDOFX_EXECUTABLE="$<TARGET_FILE:pidofx>"
  PIDOFX_VERSION="0.7.2"
  PIDOFX_REPO_ROOT="${PIDOFX_REPO_ROOT}"
)
add_dependencies(pidofx_tests pidofx)
add_test(NAME pidofx_tests COMMAND pidofx_tests)
set_tests_properties(pidofx_tests PROPERTIES WORKING_DIRECTORY "$<TARGET_FILE_DIR:pidofx>")
find_package(Python3 COMPONENTS Interpreter REQUIRED)
add_test(NAME pidofx_command_line COMMAND "${Python3_EXECUTABLE}"
  "${CMAKE_CURRENT_SOURCE_DIR}/command_line.py" "$<TARGET_FILE:pidofx>")
set_tests_properties(pidofx_command_line PROPERTIES TIMEOUT 45)
