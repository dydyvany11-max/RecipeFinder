$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'android-env.ps1')
$root = Split-Path $PSScriptRoot -Parent
$asciiRoot = 'B:\CodexDependencies\RecipeFinder\project'
if (!(Test-Path -LiteralPath $asciiRoot)) {
    New-Item -ItemType Junction -Path $asciiRoot -Target $root | Out-Null
}
$env:STUDIO_PROPERTIES = 'B:\CodexDependencies\RecipeFinder\studio.properties'
$studio = 'B:\CodexDependencies\RecipeFinder\AndroidStudio\bin\studio64.exe'
if (!(Test-Path -LiteralPath $studio)) { throw 'Android Studio is not installed at the configured local path.' }
Start-Process -FilePath $studio -ArgumentList (Join-Path $asciiRoot 'frontend\android') -WindowStyle Hidden
