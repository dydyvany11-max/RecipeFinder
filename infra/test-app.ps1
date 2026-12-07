param([string]$BaseUrl = 'http://localhost:18080')
$ErrorActionPreference = 'Stop'
$api = "$BaseUrl/api/v1"
$results = [System.Collections.Generic.List[string]]::new()
function Check($condition, [string]$name) { if (!$condition) { throw "FAIL: $name" }; $results.Add($name); Write-Host "PASS: $name" }
function Call([string]$method, [string]$path, $body = $null, [string]$token = '', [int]$status = 200) {
    $args = @{ Uri = "$api$path"; Method = $method; SkipHttpErrorCheck = $true }
    if ($token) { $args.Headers = @{ Authorization = "Bearer $token" } }
    if ($null -ne $body) { $args.ContentType = 'application/json'; $args.Body = ($body | ConvertTo-Json -Depth 10 -Compress) }
    $r = Invoke-WebRequest @args
    if ([int]$r.StatusCode -ne $status) { throw "Expected $status for $method $path, got $($r.StatusCode): $($r.Content)" }
    if ($r.Content) { return $r.Content | ConvertFrom-Json }
}
function V7([string]$id) { return $id -match '^[a-f0-9]{8}-[a-f0-9]{4}-7[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$' }
$suffix = [Guid]::NewGuid().ToString('N').Substring(0,10)
$login = "verify_$suffix"
$password = 'Check_' + [Guid]::NewGuid().ToString('N')
$a = Call POST '/auth/register' @{login=$login;email="$login@example.com";password=$password;displayName='Проверка приложения'}
$b = Call POST '/auth/register' @{login="${login}_b";email="${login}_b@example.com";password=$password}
$token = $a.accessToken
Check ((V7 $a.user.id) -and $a.accessToken.Length -eq 64 -and $a.refreshToken.Length -eq 64 -and !$a.PSObject.Properties['serverJwt']) 'UUIDv7 account; opaque client credentials; JWT not exposed'
$null = Call POST '/auth/register' @{login=$login.ToUpperInvariant();email="dup_$login@example.com";password=$password} '' 409
$null = Call POST '/auth/register' @{login="dup_$login";email=" $login@EXAMPLE.COM ";password=$password} '' 409
$null = Call POST '/auth/login' @{identity=$login;password='wrong'} '' 401
$emailLogin = Call POST '/auth/login' @{identity=" $login@EXAMPLE.COM ";password=$password}
Check ($emailLogin.user.id -eq $a.user.id) 'Email and login normalization; duplicate prevention; bad-password denial'
$null = Call GET '/favorites' $null '' 401
$feed = Call GET '/recipes?limit=2'
$next = Call GET "/recipes?limit=2&cursor=$($feed.nextCursor)"
Check ($feed.items.Count -eq 2 -and $next.items.Count -eq 2 -and !($next.items.id | Where-Object { $_ -in $feed.items.id })) 'Cursor pagination without duplicates'
Check (($feed.items | Where-Object { !(V7 $_.id) }).Count -eq 0) 'Catalog uses UUIDv7'
$r = @{title="Проверочный рецепт $suffix";cookTimeMin=12;servings=2;tags=@('проверка');ingredients=@(@{name='Мука';amount=200;unit='g'});steps=@('Смешать ингредиенты.','Приготовить до готовности.');difficulty='easy';visibility='private';version=1}
$saved = Call POST '/recipes' $r $token 201
Check ((V7 $saved.id) -and $saved.authorId -eq $a.user.id) 'Create recipe; owner assigned by server'
$null = Call GET "/recipes/$($saved.id)" $null '' 404
$null = Call GET "/recipes/$($saved.id)" $null $b.accessToken 404
$null = Call PUT "/recipes/$($saved.id)" $r $b.accessToken 404
$null = Call DELETE "/recipes/$($saved.id)" $null $b.accessToken 404
Check $true 'Private recipe hidden; another user cannot edit or delete it'
$r.visibility='public'
$updated = Call PUT "/recipes/$($saved.id)" $r $token
$null = Call PUT "/recipes/$($saved.id)" $r $token 409
Check ($updated.version -eq 2) 'Optimistic concurrency rejects stale edit'
$bad = $r.Clone();$bad.servings=0
$null = Call POST '/recipes' $bad $token 400
$bad = $r.Clone();$bad.ingredients=@(@{name='Мука';amount=-1;unit='g'})
$null = Call POST '/recipes' $bad $token 400
Check $true 'Domain invariants reject zero servings and negative amounts'
$null = Call PUT "/favorites/$($saved.id)" $null $token 204
$null = Call PUT "/favorites/$($saved.id)" $null $token 204
$fav = Call GET '/favorites' $null $token
Check ((@($fav.items | Where-Object id -EQ $saved.id)).Count -eq 1) 'Idempotent favorites'
$shopping = Call POST "/shopping/from-recipe/$($saved.id)" $null $token
$shopping = Call POST "/shopping/from-recipe/$($saved.id)" $null $token
$item = $shopping.items | Where-Object name -EQ 'Мука'
Check ($item.amount -eq 400 -and (V7 $item.id) -and (V7 $shopping.id)) 'Shopping persists; duplicate ingredients merged; item UUIDv7'
$other = Call GET '/shopping' $null $b.accessToken
Check ($other.items.Count -eq 0) 'Shopping ownership is isolated'
$shopping = Call PATCH "/shopping/items/$($item.id)" @{checked=$true} $token
Check (($shopping.items | Where-Object id -EQ $item.id).checked) 'Shopping checkbox persists'
$shopping = Call DELETE '/shopping/checked' $null $token
Check ($shopping.items.Count -eq 0) 'Remove purchased ingredients'
$null = Call POST '/photos' @{url='https://example.com/photo.jpg'} $token 400
Check $true 'Photo URL input rejected'
# A real PNG file exercises multipart upload, metadata ownership and serving.
$png = Join-Path ([IO.Path]::GetTempPath()) "rf-$suffix.png"
try {
    [IO.File]::WriteAllBytes($png,[Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aK1sAAAAASUVORK5CYII='))
    $http = [System.Net.Http.HttpClient]::new()
    $http.DefaultRequestHeaders.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer',$token)
    $form = [System.Net.Http.MultipartFormDataContent]::new()
    $part = [System.Net.Http.ByteArrayContent]::new([IO.File]::ReadAllBytes($png))
    $part.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::new('image/png')
    $form.Add($part,'photo','photo.png')
    try {
        $photoResponse = $http.PostAsync("$api/photos",$form).GetAwaiter().GetResult()
        $photoBody = $photoResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        if ([int]$photoResponse.StatusCode -ne 201) { throw "Photo upload failed: $photoBody" }
        $photo = $photoBody | ConvertFrom-Json
    } finally { $form.Dispose(); $http.Dispose() }
    Check (V7 $photo.id) 'File photo upload returns UUIDv7'
    $null = Call GET "/photos/$($photo.id)" $null '' 404
    $r.photoId=$photo.id;$r.version=2
    $null = Call PUT "/recipes/$($saved.id)" $r $token
    $publicPhoto = Invoke-WebRequest "$api/photos/$($photo.id)" -SkipHttpErrorCheck
    Check ($publicPhoto.StatusCode -eq 200 -and $publicPhoto.Headers.'Content-Type' -eq 'image/png') 'Published photo is served as an image'
    $null = Call POST '/recipes' $r $b.accessToken 400
    Check $true 'Cannot attach another user photo'
} finally { Remove-Item -LiteralPath $png -ErrorAction SilentlyContinue }
$oldAccess = $a.accessToken
$renewed = Call POST '/auth/refresh' @{refreshToken=$a.refreshToken}
$null = Call GET '/me' $null $oldAccess 401
$me = Call GET '/me' $null $renewed.accessToken
Check ($me.id -eq $a.user.id -and $renewed.refreshToken -ne $a.refreshToken) 'Refresh rotates both credentials and invalidates old access'
$null = Call POST '/auth/refresh' @{refreshToken=$a.refreshToken} '' 401
$null = Call GET '/me' $null $renewed.accessToken 401
Check $true 'Refresh replay revokes session'
$again = Call POST '/auth/login' @{identity=$login;password=$password}
$null = Call DELETE "/recipes/$($saved.id)" $null $again.accessToken 204
$null = Call GET "/recipes/$($saved.id)" $null '' 404
$null = Call POST '/auth/logout' $null $again.accessToken 204
$null = Call GET '/me' $null $again.accessToken 401
Check $true 'Delete recipe and logout revoke access'
$results | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'app-test-results.json') -Encoding utf8
Write-Host "Completed $($results.Count) checks. Test accounts use the prefix verify_."
