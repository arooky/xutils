function(xutils_configure_msvc_includes)
  if(NOT MSVC OR NOT CMAKE_GENERATOR MATCHES "^Ninja")
    return()
  endif()

  set(probe_dir "${CMAKE_BINARY_DIR}/CMakeFiles/xutils-showincludes")
  file(MAKE_DIRECTORY "${probe_dir}")
  file(WRITE "${probe_dir}/依赖.hpp" "\n")
  file(WRITE "${probe_dir}/probe.cpp" "#include \"依赖.hpp\"\n")
  execute_process(
    COMMAND "${CMAKE_COMMAND}" -E env VSLANG=1033
      "${CMAKE_CXX_COMPILER}" /nologo /utf-8 /showIncludes /c probe.cpp /Foprobe.obj
      /sourceDependencies dependencies.json
    WORKING_DIRECTORY "${probe_dir}"
    RESULT_VARIABLE result
    OUTPUT_FILE "${probe_dir}/stdout.raw"
    ERROR_FILE "${probe_dir}/stderr.raw"
  )
  file(READ "${probe_dir}/stdout.raw" output)
  set(encoding UTF-8)
  if(NOT output MATCHES "依赖\\.hpp")
    set(encoding OEM)
    execute_process(COMMAND "${CMAKE_COMMAND}" -E cat "${probe_dir}/stdout.raw"
      OUTPUT_VARIABLE output ENCODING OEM)
  endif()
  file(WRITE "${probe_dir}/output.log" "${output}")
  if(NOT result EQUAL 0 OR NOT output MATCHES "(^|\n)([^\r\n]+:[ \t]+)[A-Za-z]:\\\\[^\r\n]*\\.hpp")
    message(FATAL_ERROR "MSVC /showIncludes 检测失败：${probe_dir}/output.log")
  endif()
  set(prefix "${CMAKE_MATCH_2}")
  file(READ "${probe_dir}/dependencies.json" dependencies)
  string(JSON header GET "${dependencies}" Data Includes 0)
  file(TO_CMAKE_PATH "${header}" header)
  string(TOLOWER "${header}" header)
  string(TOLOWER "${probe_dir}/依赖.hpp" expected_header)
  if(NOT header STREQUAL expected_header)
    message(FATAL_ERROR "MSVC /sourceDependencies 未正确保存 Unicode 头路径")
  endif()
  message(STATUS "MSVC /showIncludes encoding=${encoding}, prefix=${prefix}; dependencies=UTF-8 JSON")

  set(CMAKE_CXX_CL_SHOWINCLUDES_PREFIX "${prefix}" PARENT_SCOPE)
  set(CMAKE_CL_SHOWINCLUDES_PREFIX "${prefix}" PARENT_SCOPE)
  set(CMAKE_CXX_DEPFILE_FORMAT gcc PARENT_SCOPE)
  set(launcher "${CMAKE_COMMAND}"
    "-DXUTILS_MSVC_ENCODING=${encoding}" "-DXUTILS_MSVC_PREFIX=${prefix}"
    -P "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/MsvcCompile.cmake" --)
  list(APPEND launcher ${CMAKE_CXX_COMPILER_LAUNCHER})
  set(CMAKE_CXX_COMPILER_LAUNCHER "${launcher}" PARENT_SCOPE)
endfunction()
