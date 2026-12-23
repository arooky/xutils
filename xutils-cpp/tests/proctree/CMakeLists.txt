add_executable(proctree_tests
  test_main.cpp
  test_tree.cpp
  test_show.cpp
  test_snapshot.cpp
  test_dot.cpp
  test_cli.cpp
  test_duration.cpp
  test_memory.cpp
  test_watch.cpp
  "${CMAKE_CURRENT_SOURCE_DIR}/../../apps/proctree/src/cli/execute.cpp"
  "${CMAKE_CURRENT_SOURCE_DIR}/../../apps/proctree/src/cli/watch.cpp"
)
target_link_libraries(proctree_tests PRIVATE proctree_core proctree_output doctest::doctest)
file(REAL_PATH "${CMAKE_CURRENT_SOURCE_DIR}/../../.." PROCTREE_REPO_ROOT)
target_compile_definitions(proctree_tests PRIVATE
  PROCTREE_EXECUTABLE="$<TARGET_FILE:proctree>"
  PROCTREE_VERSION="0.7.1"
  PROCTREE_REPO_ROOT="${PROCTREE_REPO_ROOT}"
)
add_dependencies(proctree_tests proctree)
if(WIN32)
  add_executable(proctree_pipe_probe pipe_probe.cpp)
  target_compile_definitions(proctree_tests PRIVATE PROCTREE_PIPE_PROBE="$<TARGET_FILE:proctree_pipe_probe>")
  add_dependencies(proctree_tests proctree_pipe_probe)
endif()
add_test(NAME proctree_tests COMMAND proctree_tests)
set_tests_properties(proctree_tests PROPERTIES
  WORKING_DIRECTORY "$<TARGET_FILE_DIR:proctree>"
  TIMEOUT 180)

add_executable(proctree_deep_probe deep_probe.cpp)
target_link_libraries(proctree_deep_probe PRIVATE proctree_core proctree_output)
add_test(NAME proctree_deep_limited COMMAND proctree_deep_probe limited)
add_test(NAME proctree_deep_full COMMAND proctree_deep_probe full)
add_test(NAME proctree_deep_json COMMAND proctree_deep_probe json)
add_test(NAME proctree_deep_quiet COMMAND proctree_deep_probe quiet)
add_test(NAME proctree_deep_dot COMMAND proctree_deep_probe dot)
add_test(NAME proctree_deep_pretty COMMAND proctree_deep_probe pretty)
add_test(NAME proctree_deep_human COMMAND proctree_deep_probe human)
add_test(NAME proctree_deep_mixed COMMAND proctree_deep_probe mixed)
add_test(NAME proctree_deep_ancestors COMMAND proctree_deep_probe ancestors)
add_test(NAME proctree_deep_duplicate COMMAND proctree_deep_probe duplicate)
set_tests_properties(proctree_deep_limited proctree_deep_full proctree_deep_json
                    proctree_deep_quiet proctree_deep_dot proctree_deep_pretty
                    proctree_deep_human proctree_deep_mixed proctree_deep_ancestors
                    proctree_deep_duplicate PROPERTIES TIMEOUT 15)
