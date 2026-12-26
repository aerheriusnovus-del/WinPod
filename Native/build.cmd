@echo off
setlocal
if not defined VCToolsInstallDir (
  if defined AIRTOSS_VCVARS (
    call "%AIRTOSS_VCVARS%"
  ) else if defined WINPOD_VCVARS (
    call "%WINPOD_VCVARS%"
  ) else (
    for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do call "%%i\VC\Auxiliary\Build\vcvars64.bat"
  )
)
if not exist "%~dp0obj" mkdir "%~dp0obj"
pushd "%~dp0obj"
cl /nologo /std:c++17 /O2 /EHsc /MT /LD /utf-8 /DUNICODE /D_UNICODE /DNOMINMAX "..\audio_policy.cpp" "..\equalizer.cpp" /link /OPT:REF /OPT:ICF /OUT:"..\AirToss.Audio.dll" ole32.lib runtimeobject.lib uuid.lib mmdevapi.lib avrt.lib
set buildresult=%ERRORLEVEL%
popd
exit /b %buildresult%
