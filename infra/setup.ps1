$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$envPath = Join-Path $root '.env'
if (!(Test-Path -LiteralPath $envPath)) {
    function New-Secret { $b = New-Object byte[] 24; $rng = [Security.Cryptography.RandomNumberGenerator]::Create(); try { $rng.GetBytes($b) } finally { $rng.Dispose() }; return [BitConverter]::ToString($b).Replace('-','').ToLowerInvariant() }
    $content = "MONGO_ROOT_USER=recipe_admin`nMONGO_ROOT_PASSWORD=$(New-Secret)`nMONGO_APP_USER=recipe_app`nMONGO_APP_PASSWORD=$(New-Secret)`n"
    [IO.File]::WriteAllText($envPath, $content)
}
$current = [IO.File]::ReadAllText($envPath)
if ($current -notmatch '(?m)^AUTH_SIGNING_KEY=') {
    $secret = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
    [IO.File]::AppendAllText($envPath, "`nAUTH_SIGNING_KEY=$secret`n")
}
Write-Host 'Local environment ready. Secrets are stored only in the ignored .env file.'
