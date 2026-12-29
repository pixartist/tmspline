@echo off
rem Builds the conforming land mesher (deploy\conform\conform.cpp, on CGAL's Mesh_3) as conform.dll for win-x64 and
rem copies it next to TmSpline.Core. Needs: Visual Studio 2022 Build Tools (C++), and in ..\..\cgal-deps the headers of
rem CGAL 6.2.1 (CGAL-6.2.1\include), Boost 1.88 (boost_1_88_0) and Eigen 3.4.0 (eigen-3.4.0). CGAL's Mesh_3 is
rem GPL-3.0-or-later, as this project is.
setlocal
set DEPS=%~dp0..\..\cgal-deps
set OUT=%~dp0..\src\TmSpline.Core\runtimes\win-x64\native
set OBJ=%~dp0conform\build
if not exist "%DEPS%\CGAL-6.2.1\include" (echo cgal-deps not found at %DEPS% & exit /b 1)
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
if not exist "%OBJ%" mkdir "%OBJ%"
if not exist "%OUT%" mkdir "%OUT%"
cl /nologo /std:c++17 /O2 /EHsc /bigobj /MT /LD /DNDEBUG /DNOMINMAX /D_USE_MATH_DEFINES /DCGAL_DISABLE_GMP=1 /DCGAL_EIGEN3_ENABLED ^
  /I"%DEPS%\CGAL-6.2.1\include" /I"%DEPS%\boost_1_88_0" /I"%DEPS%\eigen-3.4.0" ^
  "%~dp0conform\conform.cpp" /Fo"%OBJ%\\" /Fe"%OUT%\conform.dll" /link /IMPLIB:"%OBJ%\conform.lib" || exit /b 1
dir /b "%OUT%"
