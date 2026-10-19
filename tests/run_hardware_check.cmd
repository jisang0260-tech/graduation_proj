@echo off
setlocal
if "%~3"=="" (
  echo Usage: run_hardware_check.cmd board1-port board2-port output-directory
  echo Close the recorder and serial monitors before running this real-board test.
  exit /b 2
)
set "HARDWARE_PORT_ONE=%~1"
set "HARDWARE_PORT_TWO=%~2"
set "HARDWARE_OUTPUT=%~f3"
pushd "%~dp0.."
set "HARDWARE_CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%HARDWARE_CSC%" set "HARDWARE_CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%HARDWARE_CSC%" (
  echo Windows .NET Framework C# compiler was not found.
  popd
  exit /b 1
)
set "HARDWARE_CHECK_EXE=%TEMP%\SensorHardwareCheck-%RANDOM%-%RANDOM%.exe"
"%HARDWARE_CSC%" /nologo /codepage:65001 /target:exe /out:"%HARDWARE_CHECK_EXE%" /reference:System.dll /reference:System.Numerics.dll recorder\CaptureModels.cs recorder\CaptureEngine.cs recorder\Dft321.cs recorder\RecordingFile.cs recorder\WaveformBuffer.cs recorder\LiveSession.cs recorder\BoardGroup.cs tests\HardwareRecorderCheck.cs
if errorlevel 1 (
  popd
  exit /b 1
)
"%HARDWARE_CHECK_EXE%" "%HARDWARE_PORT_ONE%" "%HARDWARE_PORT_TWO%" "%HARDWARE_OUTPUT%"
set "HARDWARE_CHECK_STATUS=%ERRORLEVEL%"
if exist "%HARDWARE_CHECK_EXE%" del "%HARDWARE_CHECK_EXE%"
popd
exit /b %HARDWARE_CHECK_STATUS%
