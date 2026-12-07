param([string]$BaseUrl = 'http://localhost:18080')
$ErrorActionPreference = 'Stop'
$base = $BaseUrl
$ready = Invoke-RestMethod "$base/health/ready"
if ($ready.status -ne 'ready') { throw 'Database readiness failed.' }
$recipes = Invoke-RestMethod "$base/api/v1/recipes"
if ($recipes.items.Count -lt 3) { throw 'Demo catalog is missing.' }
$filtered = Invoke-RestMethod "$base/api/v1/recipes?maxTime=10&limit=1"
if ($filtered.items.Count -ne 1 -or $filtered.items[0].cookTimeMin -gt 10) { throw 'Filtering failed.' }
$one = Invoke-RestMethod "$base/api/v1/recipes/$($recipes.items[0].id)"
if ($one.ingredients.Count -eq 0 -or $one.steps.Count -eq 0) { throw 'Recipe details failed.' }
foreach ($case in @(@('/api/v1/recipes?limit=0',400),@('/api/v1/recipes/not-an-id',404))) {
  $response = Invoke-WebRequest "$base$($case[0])" -SkipHttpErrorCheck
  if ($response.StatusCode -ne $case[1]) { throw "Expected HTTP $($case[1]) for $($case[0])" }
}
Write-Host 'PASS: database readiness, catalog, filtering, details, validation and 404.'
