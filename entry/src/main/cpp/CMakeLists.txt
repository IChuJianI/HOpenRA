cmake_minimum_required(VERSION 3.5.0)
project(entry)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_library(entry SHARED
    napi_init.cpp
    status.cpp
    egl_renderer.cpp
    cursor.cpp
    perf.cpp
    dotnet_host.cpp
)

target_include_directories(entry PRIVATE
    ${CMAKE_CURRENT_SOURCE_DIR}
)

target_compile_options(entry PRIVATE -pthread)

target_link_libraries(entry PUBLIC
    libace_napi.z.so
    libnative_window.so
    libhilog_ndk.z.so
    EGL
    GLESv3
    dl
)

# OpenAL 1.1 compatible software mixer, loaded by the managed sound engine
# (DllImport "soft_oal") and rendered through OHAudio at runtime.
add_library(soft_oal SHARED
    audio/soft_oal.cpp
)

target_include_directories(soft_oal PRIVATE
    ${CMAKE_CURRENT_SOURCE_DIR}
)

target_compile_options(soft_oal PRIVATE -pthread)

target_link_libraries(soft_oal PUBLIC dl)
