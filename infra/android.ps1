param([switch]$BuildOnly)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'android-env.ps1')
$root = Split-Path $PSScriptRoot -Parent
$asciiRoot = 'B:\CodexDependencies\RecipeFinder\project'
if (!(Test-Path -LiteralPath $asciiRoot)) {
    New-Item -ItemType Junction -Path $asciiRoot -Target $root | Out-Null
}
Push-Location (Join-Path $asciiRoot 'frontend')
try {
    if ($BuildOnly) {
        & './android/gradlew.bat' -p android assembleDebug '-PreactNativeArchitectures=x86_64' --no-daemon --max-workers=4
    } else {
        node './node_modules/react-native/cli.js' run-android --no-packager --active-arch-only
    }
    if ($LASTEXITCODE -ne 0) { throw 'Android command failed.' }
} finally { Pop-Location }
