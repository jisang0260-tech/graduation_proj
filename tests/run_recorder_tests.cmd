@echo off
setlocal
pushd "%~dp0.."
set "RECORDER_CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%RECORDER_CSC%" set "RECORDER_CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%RECORDER_CSC%" (
  echo Windows .NET Framework 4 C# compiler was not found.
  popd
  exit /b 1
)
set "RECORDER_TEST_EXE=%TEMP%\Gy61RecorderTests-%RANDOM%-%RANDOM%.exe"
"%RECORDER_CSC%" /nologo /codepage:65001 /target:exe /out:"%RECORDER_TEST_EXE%" /reference:System.dll /reference:System.Numerics.dll recorder\CaptureModels.cs recorder\CaptureEngine.cs recorder\Dft321.cs recorder\RecordingFile.cs recorder\WaveformBuffer.cs recorder\LiveSession.cs recorder\BoardGroup.cs tests\Dft321Tests.cs tests\Dft321CsvTests.cs tests\RecorderTests.cs tests\LiveSessionTests.cs tests\BoardGroupTests.cs
if errorlevel 1 (
  popd
  exit /b 1
)
"%RECORDER_TEST_EXE%"
set "RECORDER_TEST_STATUS=%ERRORLEVEL%"
if exist "%RECORDER_TEST_EXE%" del "%RECORDER_TEST_EXE%"
popd
if /i not "%~1"=="--no-pause" pause
exit /b %RECORDER_TEST_STATUS%
