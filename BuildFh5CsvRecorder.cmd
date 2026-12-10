@echo off
setlocal
pushd "%~dp0"
set "FH5_CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%FH5_CSC%" set "FH5_CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%FH5_CSC%" (
  echo Windows .NET Framework 4 C# compiler was not found.
  popd
  exit /b 1
)
if not exist "dist\Fh5CsvRecorder" mkdir "dist\Fh5CsvRecorder"
"%FH5_CSC%" /nologo /codepage:65001 /optimize+ /target:exe /out:dist\Fh5CsvRecorder\Fh5CsvRecorder.exe tools\Fh5CsvRecorder.cs
if errorlevel 1 (
  popd
  exit /b 1
)
echo Built: dist\Fh5CsvRecorder\Fh5CsvRecorder.exe
popd
exit /b 0
