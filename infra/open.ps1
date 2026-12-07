$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'android-env.ps1')
$healthy = $false
try { $healthy = (Invoke-RestMethod 'http://127.0.0.1:18080/health/ready' -TimeoutSec 3).status -eq 'ready' } catch { }
if (!$healthy) {
    & docker info *> $null
    if ($LASTEXITCODE -ne 0) {
        Start-Process 'C:\Program Files\Docker\Docker\Docker Desktop.exe' -WindowStyle Hidden
        $dockerReady = $false
        for ($attempt=0; $attempt -lt 60; $attempt++) {
            & docker info *> $null
            if ($LASTEXITCODE -eq 0) { $dockerReady = $true; break }
            Start-Sleep -Seconds 2
        }
        if (!$dockerReady) { throw 'Docker Desktop не запустился. Откройте его и повторите.' }
    }
    & (Join-Path $PSScriptRoot 'start.ps1')
}
& (Join-Path $PSScriptRoot 'emulator.ps1')
$serial = $null
for ($attempt=0; $attempt -lt 90; $attempt++) {
    $devices = & adb devices
    foreach ($line in $devices) {
        if ($line -match '^(emulator-\d+)\s+device$') {
            $candidate = $Matches[1]
            $avd = & adb -s $candidate emu avd name 2>$null
            if ($avd -contains 'RecipeFinder_API35') {
                $booted = & adb -s $candidate shell getprop sys.boot_completed 2>$null
                if ($booted -match '^1') { $serial = $candidate; break }
            }
        }
    }
    if ($serial) { break }
    Start-Sleep -Seconds 2
}
if (!$serial) { throw 'Эмулятор не загрузился. Проверьте его окно.' }
$apk = Join-Path $root 'frontend/android/app/build/outputs/apk/debug/app-debug.apk'
if (!(Test-Path -LiteralPath $apk)) { & (Join-Path $PSScriptRoot 'android.ps1') -BuildOnly }
& adb -s $serial install -r $apk
if ($LASTEXITCODE -ne 0) { throw 'Не удалось установить приложение.' }
& adb -s $serial shell input keyevent 224
& adb -s $serial shell wm dismiss-keyguard
& adb -s $serial shell am start -n com.recipefinder/.MainActivity
