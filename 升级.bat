@echo off
setlocal
rem Start the highest numeric version, independent of file modification time.
set "QH_LAUNCH_ROOT=%~dp0"
powershell.exe -NoProfile -Command "$root = $env:QH_LAUNCH_ROOT; $files = Get-ChildItem -LiteralPath (Join-Path $root 'dist') -Filter 'quickHide-*.exe' -ErrorAction SilentlyContinue; $latest = $files | Where-Object { $_.BaseName -match '^quickHide-\d+(\.\d+){1,3}$' } | Sort-Object { [version]($_.BaseName.Substring(10)) } -Descending | Select-Object -First 1; if (!$latest) { Write-Error 'No versioned executable found. Run build.bat first.'; exit 1 }; Start-Process -FilePath $latest.FullName"
exit /b %ERRORLEVEL%
