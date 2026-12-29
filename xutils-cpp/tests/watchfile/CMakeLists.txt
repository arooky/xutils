add_executable(watchfile_argv_echo argv_echo.cpp)
add_executable(watchfile_diagnostic_driver diagnostic_driver.cpp)
target_link_libraries(watchfile_diagnostic_driver PRIVATE watchfile_cli)
add_executable(watchfile_overflow_driver overflow_driver.cpp)
target_link_libraries(watchfile_overflow_driver PRIVATE watchfile_cli)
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
  test_output.cpp
  test_spawn.cpp
)
target_link_libraries(watchfile_tests PRIVATE watchfile_core watchfile_output doctest::doctest)
file(REAL_PATH "${CMAKE_CURRENT_SOURCE_DIR}/../../.." WATCHFILE_REPO_ROOT)
target_compile_definitions(watchfile_tests PRIVATE
  WATCHFILE_EXECUTABLE="$<TARGET_FILE:watchfile>"
  WATCHFILE_ARGV_ECHO="$<TARGET_FILE:watchfile_argv_echo>"
  WATCHFILE_DIAGNOSTIC_DRIVER="$<TARGET_FILE:watchfile_diagnostic_driver>"
  WATCHFILE_VERSION="0.9.0"
  WATCHFILE_REPO_ROOT="${WATCHFILE_REPO_ROOT}"
)
add_dependencies(watchfile_tests watchfile watchfile_argv_echo watchfile_diagnostic_driver watchfile_overflow_driver)
add_test(NAME watchfile_tests COMMAND watchfile_tests)
set_tests_properties(watchfile_tests PROPERTIES WORKING_DIRECTORY "$<TARGET_FILE_DIR:watchfile>")
find_package(Python3 COMPONENTS Interpreter REQUIRED)
add_test(NAME watchfile_overflow COMMAND "${Python3_EXECUTABLE}"
  "${CMAKE_CURRENT_SOURCE_DIR}/overflow_acceptance.py" "$<TARGET_FILE:watchfile_overflow_driver>")
set_tests_properties(watchfile_overflow PROPERTIES TIMEOUT 45)
add_test(NAME watchfile_help_tasks COMMAND "${Python3_EXECUTABLE}"
  "${CMAKE_CURRENT_SOURCE_DIR}/help_tasks.py" --executable "$<TARGET_FILE:watchfile>")
add_test(NAME watchfile_prepared_diff COMMAND "${Python3_EXECUTABLE}"
  "${CMAKE_CURRENT_SOURCE_DIR}/reliability_acceptance.py"
  --executable "$<TARGET_FILE:watchfile>" --driver "$<TARGET_FILE:watchfile_diagnostic_driver>" --prepared-only)
add_test(NAME watchfile_then_control COMMAND "${Python3_EXECUTABLE}"
  "${CMAKE_CURRENT_SOURCE_DIR}/then_acceptance.py"
  --executable "$<TARGET_FILE:watchfile>" --driver "$<TARGET_FILE:watchfile_diagnostic_driver>")
set_tests_properties(watchfile_then_control PROPERTIES TIMEOUT 90)
