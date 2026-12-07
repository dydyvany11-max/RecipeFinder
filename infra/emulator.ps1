$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'android-env.ps1')
$running = Get-CimInstance Win32_Process | Where-Object { $_.Name -like 'qemu-system-*' -and $_.CommandLine -like '*RecipeFinder_API35*' }
if (!$running) {
    Start-Process -FilePath "$env:ANDROID_HOME\emulator\emulator.exe" -ArgumentList '-avd','RecipeFinder_API35','-no-snapshot','-no-audio','-gpu','swiftshader_indirect','-memory','2048' -WindowStyle Normal
}
