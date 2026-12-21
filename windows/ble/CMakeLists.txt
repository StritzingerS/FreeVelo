# FreeVelo Bluetooth LE plugin for Windows (FreeVeloBle.dll, x64), used by the Unity app.
# Build (Visual Studio 2022 with "Desktop development with C++", Windows SDK 10.0.22000 or newer):
#   cmake -S windows/ble -B windows/ble/build -A x64
#   cmake --build windows/ble/build --config Release
cmake_minimum_required(VERSION 3.20)
project(FreeVeloBle LANGUAGES CXX)

if(NOT MSVC)
  message(FATAL_ERROR "FreeVeloBle needs MSVC (C++/WinRT)")
endif()

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
# Static runtime: friends do not need the Visual C++ Redistributable.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

add_library(FreeVeloBle SHARED FreeVeloBle.cpp)
target_compile_definitions(FreeVeloBle PRIVATE WIN32_LEAN_AND_MEAN NOMINMAX _WIN32_WINNT=0x0A00)
target_compile_options(FreeVeloBle PRIVATE /EHsc /permissive- /W4 /utf-8 /bigobj)
target_link_libraries(FreeVeloBle PRIVATE windowsapp ole32)
