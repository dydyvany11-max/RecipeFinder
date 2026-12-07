$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
& (Join-Path $PSScriptRoot 'setup.ps1')
$localNuget = 'B:\CodexDependencies\RecipeFinder\nuget'
if (!$env:NUGET_PACKAGES -and (Test-Path -LiteralPath $localNuget)) {
    $env:NUGET_PACKAGES = $localNuget
}
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (!$dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
& $dotnet publish (Join-Path $root 'backend/src/RecipeFinder.Api/RecipeFinder.Api.csproj') -c Release -o (Join-Path $root 'backend/publish')
if ($LASTEXITCODE -ne 0) { throw 'Backend publish failed.' }
$composeArgs = @('compose','--env-file',(Join-Path $root '.env'),'-f',(Join-Path $root 'docker/compose.yaml'),'-f',(Join-Path $root 'docker/compose.local.yaml'))
& docker @composeArgs up -d --wait --wait-timeout 90 mongo
if ($LASTEXITCODE -ne 0) { throw 'MongoDB startup failed.' }
& docker @composeArgs build api
if ($LASTEXITCODE -ne 0) { throw 'API image build failed.' }
& docker @composeArgs stop api
$values = @{}
foreach ($line in [IO.File]::ReadAllLines((Join-Path $root '.env'))) {
    if ($line -match '^([A-Z_]+)=(.*)$') { $values[$Matches[1]] = $Matches[2] }
}
$adminUri = 'mongodb://' + [Uri]::EscapeDataString($values['MONGO_ROOT_USER']) + ':' + [Uri]::EscapeDataString($values['MONGO_ROOT_PASSWORD']) + '@mongo:27017/recipefinder?authSource=admin'
# Administrative credentials are used by this short-lived migration container only.
& docker @composeArgs run --rm --no-deps -e "Mongo__ConnectionString=$adminUri" api --migrate
if ($LASTEXITCODE -ne 0) { throw 'Migration failed; API remains stopped. Source records are backed up in backup_003.' }
$adminUri = $null
& docker @composeArgs up -d api
if ($LASTEXITCODE -ne 0) { throw 'API startup failed.' }
