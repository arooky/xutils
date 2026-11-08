add_executable(watchfile_argv_echo argv_echo.cpp)
if(MSVC)
  target_compile_options(watchfile_argv_echo PRIVATE /EHsc)
endif()

add_executable(watchfile_tests
  test_main.cpp
  test_duration.cpp
  test_debounce.cpp
  test_glob.cpp
  test_ext.cpp
  test_hash.cpp
  test_diff.cpp
  test_snapshot.cpp
  test_cli.cpp
  test_spawn.cpp
)
target_link_libraries(watchfile_tests PRIVATE watchfile_core watchfile_output doctest::doctest)
file(REAL_PATH "${CMAKE_CURRENT_SOURCE_DIR}/../../.." WATCHFILE_REPO_ROOT)
target_compile_definitions(watchfile_tests PRIVATE
  WATCHFILE_EXECUTABLE="$<TARGET_FILE:watchfile>"
  WATCHFILE_ARGV_ECHO="$<TARGET_FILE:watchfile_argv_echo>"
  WATCHFILE_VERSION="0.8.0"
  WATCHFILE_REPO_ROOT="${WATCHFILE_REPO_ROOT}"
)
add_dependencies(watchfile_tests watchfile watchfile_argv_echo)
add_test(NAME watchfile_tests COMMAND watchfile_tests)
set_tests_properties(watchfile_tests PROPERTIES WORKING_DIRECTORY "$<TARGET_FILE_DIR:watchfile>")
