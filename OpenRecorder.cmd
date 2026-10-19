@echo off
setlocal
pushd "%~dp0"
set "RECORDER_CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%RECORDER_CSC%" set "RECORDER_CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%RECORDER_CSC%" (
  echo Windows .NET Framework 4 C# compiler was not found.
  pause
  popd
  exit /b 1
)
if not exist "bin" mkdir "bin"
"%RECORDER_CSC%" /nologo /codepage:65001 /optimize+ /target:winexe /out:bin\SensorCsvRecorder.exe /reference:System.dll /reference:System.Numerics.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll recorder\CaptureModels.cs recorder\CaptureEngine.cs recorder\Dft321.cs recorder\RecordingFile.cs recorder\WaveformBuffer.cs recorder\DemoConnection.cs recorder\LiveSession.cs recorder\BoardGroup.cs recorder\WaveformPanel.cs recorder\RecorderWindow.cs
if errorlevel 1 (
  echo Recorder build failed. Please keep the recorder window closed and try again.
  pause
  popd
  exit /b 1
)
if /i "%~1"=="--build-only" (
  popd
  exit /b 0
)
start "" "%CD%\bin\SensorCsvRecorder.exe"
popd
exit /b 0
