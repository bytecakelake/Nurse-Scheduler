# SAT 전용 google-ortools-native 빌드
#
# 공식 Google.OrTools NuGet 패키지의 관리 어셈블리(Google.OrTools.dll)는 그대로 두고,
# 그 어셈블리가 P/Invoke로 호출하는 native 라이브러리만 CP-SAT 범위로 줄여 다시 빌드한다.
# 앱이 사용하는 SWIG 모듈은 Sat, Util(Domain), Init 세 가지뿐이므로 이 세 모듈의 래퍼만 만든다.
#
# 1단계(build.sh): OR-Tools를 정적 라이브러리로, 외부 LP/MIP 솔버 없이 설치한다.
# 2단계(이 파일): SWIG 래퍼 3종을 그 정적 라이브러리와 링크해 하나의 공유 라이브러리로 만든다.
#                 내보내는 심볼을 SWIG 진입점으로 제한하고 섹션 단위 GC로 쓰지 않는 코드를 버린다.
cmake_minimum_required(VERSION 3.24)
project(ortools_sat_native LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

set(ORTOOLS_SOURCE_DIR "" CACHE PATH "OR-Tools 소스 트리(.i 파일 위치). 설치된 버전과 같은 커밋이어야 한다.")
if(NOT EXISTS "${ORTOOLS_SOURCE_DIR}/ortools/sat/csharp/sat.i")
  message(FATAL_ERROR "ORTOOLS_SOURCE_DIR가 OR-Tools 소스 트리를 가리키지 않습니다: '${ORTOOLS_SOURCE_DIR}'")
endif()

find_package(ortools CONFIG REQUIRED)

# MSVC에서 ortools::ortools는 /WHOLEARCHIVE:ortools를 INTERFACE 링크 옵션으로 내보낸다.
# 그러면 라우팅·선형 솔버까지 DLL에 모두 들어가므로, 참조되는 오브젝트만 링크되도록 제거한다.
# (Linux/macOS 정적 링크와 같은 동작)
get_target_property(_ortools_link_opts ortools::ortools INTERFACE_LINK_OPTIONS)
if(_ortools_link_opts)
  list(FILTER _ortools_link_opts EXCLUDE REGEX "WHOLEARCHIVE")
  set_target_properties(ortools::ortools PROPERTIES INTERFACE_LINK_OPTIONS "${_ortools_link_opts}")
endif()
find_package(SWIG 4 REQUIRED)
include(UseSWIG)

# OR-Tools cmake/dotnet.cmake와 같은 SWIG 플래그를 써야 관리 어셈블리와 진입점 이름이 일치한다.
set(CMAKE_SWIG_FLAGS "-I${ORTOOLS_SOURCE_DIR}" "-DOR_DLL=")
if(UNIX AND NOT APPLE)
  list(APPEND CMAKE_SWIG_FLAGS "-DSWIGWORDSIZE64")
endif()

set(DOTNET_PROJECT Google.OrTools)
set(_swig_out "${PROJECT_BINARY_DIR}/swig")
set(_sat_modules
  # "<.i 경로>|<SWIG 모듈 이름>|<C# 네임스페이스>"
  "ortools/sat/csharp/sat.i|operations_research_sat|${DOTNET_PROJECT}.Sat"
  "ortools/util/csharp/sorted_interval_list.i|operations_research_util|${DOTNET_PROJECT}.Util"
  "ortools/init/csharp/init.i|operations_research_init|${DOTNET_PROJECT}.Init")

get_target_property(_ortools_defs ortools::ortools INTERFACE_COMPILE_DEFINITIONS)
if(NOT _ortools_defs)
  set(_ortools_defs "")
endif()

set(_wrapper_targets)
foreach(_entry IN LISTS _sat_modules)
  string(REPLACE "|" ";" _parts "${_entry}")
  list(GET _parts 0 _iface)
  list(GET _parts 1 _module)
  list(GET _parts 2 _namespace)
  set(_src "${ORTOOLS_SOURCE_DIR}/${_iface}")
  get_filename_component(_name "${_iface}" NAME_WE)

  set_property(SOURCE "${_src}" PROPERTY CPLUSPLUS ON)
  set_property(SOURCE "${_src}" PROPERTY SWIG_MODULE_NAME ${_module})
  set_property(SOURCE "${_src}" PROPERTY COMPILE_DEFINITIONS ${_ortools_defs} ABSL_MUST_USE_RESULT=)
  set_property(SOURCE "${_src}" PROPERTY COMPILE_OPTIONS -namespace ${_namespace} -dllimport google-ortools-native)

  swig_add_library(dotnet_${_name}
    TYPE OBJECT
    LANGUAGE csharp
    OUTPUT_DIR "${_swig_out}/${_name}"
    OUTFILE_DIR "${_swig_out}/${_name}"
    SOURCES "${_src}")
  set_target_properties(dotnet_${_name} PROPERTIES SWIG_USE_TARGET_INCLUDE_DIRECTORIES ON)
  target_include_directories(dotnet_${_name} PRIVATE "${ORTOOLS_SOURCE_DIR}")
  target_link_libraries(dotnet_${_name} PRIVATE ortools::ortools)
  list(APPEND _wrapper_targets dotnet_${_name})
endforeach()

add_library(google-ortools-native SHARED "")
set_target_properties(google-ortools-native PROPERTIES PREFIX "")
foreach(_t IN LISTS _wrapper_targets)
  target_sources(google-ortools-native PRIVATE $<TARGET_OBJECTS:${_t}>)
endforeach()
target_link_libraries(google-ortools-native PRIVATE ortools::ortools)

if(APPLE)
  target_link_options(google-ortools-native PRIVATE
    "LINKER:-dead_strip"
    "LINKER:-exported_symbols_list,${PROJECT_SOURCE_DIR}/exports.darwin.txt")
  set_target_properties(google-ortools-native PROPERTIES INSTALL_RPATH "@loader_path")
elseif(UNIX)
  target_link_options(google-ortools-native PRIVATE
    "LINKER:--gc-sections"
    "LINKER:--version-script=${PROJECT_SOURCE_DIR}/exports.map"
    "LINKER:--as-needed"
    "-static-libstdc++"
    "-static-libgcc")
  set_target_properties(google-ortools-native PROPERTIES
    INSTALL_RPATH "$ORIGIN"
    LINK_DEPENDS "${PROJECT_SOURCE_DIR}/exports.map")
endif()
# Windows(MSVC): SWIGEXPORT가 __declspec(dllexport)이므로 정적 라이브러리 심볼은 내보내지 않으며,
# /OPT:REF(Release 기본값)가 참조되지 않는 코드를 제거한다.

install(TARGETS google-ortools-native
  LIBRARY DESTINATION .
  RUNTIME DESTINATION .
  # Windows 가져오기 라이브러리(.lib)는 배포하지 않는다.
  ARCHIVE DESTINATION _import EXCLUDE_FROM_ALL)
