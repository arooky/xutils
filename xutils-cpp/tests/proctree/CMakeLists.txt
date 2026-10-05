add_executable(proctree_tests
  test_main.cpp
  test_tree.cpp
  test_show.cpp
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
  PROCTREE_VERSION="0.5.1"
  PROCTREE_REPO_ROOT="${PROCTREE_REPO_ROOT}"
)
add_dependencies(proctree_tests proctree)
add_test(NAME proctree_tests COMMAND proctree_tests)
set_tests_properties(proctree_tests PROPERTIES WORKING_DIRECTORY "$<TARGET_FILE_DIR:proctree>")
