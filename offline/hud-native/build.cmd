@echo off
setlocal
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars32.bat" || exit /b 1
set "HERE=%~dp0"
set "OUT=%HERE%..\runtime"
cl /nologo /std:c++20 /O2 /MT /W3 /utf-8 /EHsc /LD "%HERE%bfol_hud.cpp" /Fo:"%HERE%bfol_hud.obj" /Fe:"%OUT%\bfol_hud.dll" /link /DYNAMICBASE /NXCOMPAT d3d9.lib gdi32.lib user32.lib pdh.lib psapi.lib || exit /b 1
echo BUILT %OUT%\bfol_hud.dll
cl /nologo /std:c++20 /O2 /MT /W3 /utf-8 /EHsc "%HERE%test_hud_d3d9.cpp" /Fo:"%HERE%test_hud_d3d9.obj" /Fe:"%HERE%test_hud_d3d9.exe" /link d3d9.lib gdi32.lib user32.lib || exit /b 1
echo BUILT %HERE%test_hud_d3d9.exe
del /q "%HERE%*.obj" "%HERE%*.exp" "%HERE%*.lib" "%OUT%\bfol_hud.exp" "%OUT%\bfol_hud.lib" 2>nul
exit /b 0
