@if /i "%~1"=="-Build" goto build
@start "" /b "%SystemRoot%\System32\conhost.exe" --headless "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0SessionManager.ps1" %*
@goto :eof
:build
@"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0SessionManager.ps1" %*
@exit /b %ERRORLEVEL%
