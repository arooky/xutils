add_executable(encx_tests
  test_main.cpp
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

add_executable(encx_atomic_failure_tests test_main.cpp test_atomic_failures.cpp)
target_link_libraries(encx_atomic_failure_tests PRIVATE encx_core doctest::doctest)
add_test(NAME encx_atomic_failure_tests COMMAND encx_atomic_failure_tests)
