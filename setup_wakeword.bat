@echo off
title VoiceNest — Offline Wake-Word Setup ("Hey Google")
echo Downloading official Vosk Win64 runtime + offline English model (~52 MB)...
echo.
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ErrorActionPreference = 'Stop';" ^
  "$base = Join-Path '%~dp0' 'wakeword';" ^
  "$tmp = Join-Path $env:TEMP 'voicenest_wakeword_setup';" ^
  "New-Item -ItemType Directory -Force -Path $base,$tmp | Out-Null;" ^
  "$whl = Join-Path $tmp 'vosk.zip';" ^
  "$mod = Join-Path $tmp 'model.zip';" ^
  "Write-Host '[1/4] Downloading Vosk Win64 runtime (13 MB)...';" ^
  "Invoke-WebRequest -Uri 'https://files.pythonhosted.org/packages/c0/4c/deb0861f7da9696f8a255f1731bb73e9412cca29c4b3888a3fcb2a930a59/vosk-0.3.45-py3-none-win_amd64.whl' -OutFile $whl;" ^
  "Write-Host '[2/4] Downloading offline model (39 MB)...';" ^
  "Invoke-WebRequest -Uri 'https://alphacephei.com/vosk/models/vosk-model-small-en-us-0.15.zip' -OutFile $mod;" ^
  "Write-Host '[3/4] Extracting DLLs...';" ^
  "$whlDir = Join-Path $tmp 'whl_ex'; if (Test-Path $whlDir) { Remove-Item -Recurse -Force $whlDir };" ^
  "Expand-Archive -Path $whl -DestinationPath $whlDir -Force;" ^
  "Get-ChildItem -Path $whlDir -Recurse -Filter '*.dll' | Copy-Item -Destination $base -Force;" ^
  "Write-Host '[4/4] Extracting offline model...';" ^
  "$modDir = Join-Path $tmp 'mod_ex'; if (Test-Path $modDir) { Remove-Item -Recurse -Force $modDir };" ^
  "Expand-Archive -Path $mod -DestinationPath $modDir -Force;" ^
  "$dstModel = Join-Path $base 'model'; if (Test-Path $dstModel) { Remove-Item -Recurse -Force $dstModel };" ^
  "$srcModel = Get-ChildItem -Path $modDir -Directory | Select-Object -First 1;" ^
  "Move-Item -Path $srcModel.FullName -Destination $dstModel;" ^
  "Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue;" ^
  "Write-Host 'Done! Offline Wake-Word pack installed in wakeword\'"
echo.
pause
