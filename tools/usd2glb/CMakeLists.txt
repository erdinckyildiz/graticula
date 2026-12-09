# usd2glb: a USD stage's meshes as one glb, for a 3D object layer (ADR-283 §5.2).
# Built in the server image's own stage against tinyusdz (Apache-2.0) at the commit
# deploy/server.Dockerfile pins; nothing of tinyusdz is in this repository.
cmake_minimum_required(VERSION 3.16)
project(usd2glb CXX)
set(CMAKE_CXX_STANDARD 14)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

set(TINYUSDZ_DIR "" CACHE PATH "A checkout of tinyusdz")
set(TINYUSDZ_BUILD_EXAMPLES OFF CACHE BOOL "" FORCE)
set(TINYUSDZ_BUILD_TESTS OFF CACHE BOOL "" FORCE)
set(TINYUSDZ_BUILD_BENCHMARKS OFF CACHE BOOL "" FORCE)
set(TINYUSDZ_WITH_TYDRA ON CACHE BOOL "" FORCE)

# tinyusdz v0.9.1 uses uint32_t and its kin without including <cstdint>, which GCC 13 and later no longer bring in
# through other headers (CI's first build, run 42369485019: "'uint32_t' does not name a type" in value-types.hh). The
# header is given to every C++ unit here rather than tinyusdz being patched, so the pinned commit stays as it is.
add_compile_options("$<$<COMPILE_LANGUAGE:CXX>:SHELL:-include cstdint>")

# tinyusdz v0.9.1 reads a binary USD's double through a uint64_t pointer into a zero-initialised double
# (StreamReader::read_double), which strict aliasing lets GCC's -O2 answer with the zero: the image's usd2glb read a
# USDC stage's metersPerUnit 0.01 as 0, and so as 1, and converted A.MUSE's elephant a hundred times too large (2026-12-09,
# arm64 and GCC 13; clang's Windows build read 0.01, as OpenUSD does). The rule is turned off rather than tinyusdz patched.
if(NOT MSVC)
  add_compile_options(-fno-strict-aliasing)
endif()

add_subdirectory(${TINYUSDZ_DIR} tinyusdz EXCLUDE_FROM_ALL)

add_executable(usd2glb usd2glb.cc)
target_include_directories(usd2glb PRIVATE ${TINYUSDZ_DIR}/src)
target_link_libraries(usd2glb PRIVATE tinyusdz_static)
