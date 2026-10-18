@echo off
setlocal
pushd "%~dp0"
call OpenRecorder.cmd --build-only
if errorlevel 1 (
  popd
  exit /b 1
)
if not exist "dist" mkdir "dist"
copy /y "bin\SensorCsvRecorder.exe" "dist\SensorCsvRecorder.exe" >nul
if errorlevel 1 (
  popd
  exit /b 1
)
copy /y "recorder\PORTABLE_README.txt" "dist\README.txt" >nul
if errorlevel 1 (
  popd
  exit /b 1
)
powershell.exe -NoProfile -Command "$ErrorActionPreference='Stop'; Add-Type -AssemblyName System.IO.Compression; Add-Type -AssemblyName System.IO.Compression.FileSystem; $stream=[System.IO.File]::Open('dist\SensorWave-Windows.zip',[System.IO.FileMode]::Create); $zip=[System.IO.Compression.ZipArchive]::new($stream,[System.IO.Compression.ZipArchiveMode]::Create,$false); try { [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,'dist\SensorCsvRecorder.exe','SensorCsvRecorder.exe') | Out-Null; [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,'dist\README.txt','README.txt') | Out-Null; [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,'docs\wiring.md','WIRING.md') | Out-Null; [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,'firmware\GY61CsvTest\GY61CsvTest.ino','firmware/GY61CsvTest/GY61CsvTest.ino') | Out-Null } finally { $zip.Dispose(); $stream.Dispose() }"
if errorlevel 1 (
  popd
  exit /b 1
)
echo Portable program: dist\SensorWave-Windows.zip
popd
exit /b 0
