@echo off
rem Builds the conforming mesher spike (conform.exe) with the Visual Studio 2022 Build Tools.
rem Needs CGAL 6.2.1, Boost 1.88 (headers) and Eigen 3.4.0 unpacked in ..\..\..\..\cgal-deps (see README.md).
setlocal
set DEPS=%~dp0..\..\..\..\cgal-deps
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
if not exist "%~dp0build" mkdir "%~dp0build"
cl /nologo /std:c++17 /O2 /EHsc /bigobj /MD /DNDEBUG /DNOMINMAX /D_USE_MATH_DEFINES /DCGAL_DISABLE_GMP=1 /DCGAL_EIGEN3_ENABLED ^
  /I"%DEPS%\CGAL-6.2.1\include" /I"%DEPS%\boost_1_88_0" /I"%DEPS%\eigen-3.4.0" ^
  /Fo"%~dp0build\\" /Fe"%~dp0build\conform.exe" "%~dp0main.cpp" || exit /b 1
