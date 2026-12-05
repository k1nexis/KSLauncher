@echo off
chcp 65001 >nul
:: Auto-elevate to Administrator if needed
net session >nul 2>&1
if %errorlevel% neq 0 (
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -Command "$p = Join-Path $env:WINDIR 'System32\drivers\etc\hosts'; if (Test-Path $p) { $lines = Get-Content -Path $p; $filtered = $lines | Where-Object { $_ -notmatch '(files\.minecraftforge\.net|adfocus\.us|adfoc\.us|adf\.ly)' }; Set-Content -Path $p -Value $filtered -Encoding UTF8 }"
echo Done! Hosts file cleaned (Forge CDN unblocked).
pause
