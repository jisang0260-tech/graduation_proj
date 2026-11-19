@echo off
setlocal
if "%~2"=="" (
  echo Usage: BuildLookupAudioPlayer.cmd LOOKUP_DIRECTORY CONVERTED_CSV_DIRECTORY
  exit /b 2
)
set "LOOKUP_SOURCE=%~f1"
set "CONVERTED_CSV_SOURCE=%~f2"
pushd "%~dp0"
set "LOOKUP_CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%LOOKUP_CSC%" set "LOOKUP_CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%LOOKUP_CSC%" (
  echo Windows .NET Framework 4 C# compiler was not found.
  popd
  exit /b 1
)
if not exist "dist\SpeedHaptics" mkdir "dist\SpeedHaptics"
"%LOOKUP_CSC%" /nologo /codepage:65001 /optimize+ /target:exe /out:dist\SpeedHaptics\SpeedHapticsBridge.exe tools\LookupFh5Bridge.cs tools\LookupBridgeAudio.cs tools\LookupBridgeSignal.cs
if errorlevel 1 (
  popd
  exit /b 1
)
"%LOOKUP_CSC%" /nologo /codepage:65001 /optimize+ /target:winexe /out:dist\SpeedHaptics\SpeedHaptics.exe /reference:System.Drawing.dll /reference:System.Windows.Forms.dll tools\LookupAudioPlayer.cs
if errorlevel 1 (
  popd
  exit /b 1
)
set "LOOKUP_PYTHON=python"
if exist ".venv\Scripts\python.exe" set "LOOKUP_PYTHON=.venv\Scripts\python.exe"
"%LOOKUP_PYTHON%" tools\prepare_lookup_audio.py "%LOOKUP_SOURCE%" "%CONVERTED_CSV_SOURCE%" "dist\SpeedHaptics\clips"
if errorlevel 1 (
  popd
  exit /b 1
)
copy /y "docs\lookup_audio_player.md" "dist\SpeedHaptics\README.md" >nul
if errorlevel 1 (
  popd
  exit /b 1
)
echo Program: dist\SpeedHaptics\SpeedHaptics.exe
popd
exit /b 0
