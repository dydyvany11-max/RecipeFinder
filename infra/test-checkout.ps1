param([string]$BaseUrl = 'http://127.0.0.1:18080')
$ErrorActionPreference = 'Stop'
$checks = 0
function Check($condition, [string]$label) {
    if (!$condition) { throw "FAIL: $label" }
    $script:checks++
    Write-Host "PASS: $label"
}
function Call([string]$Method, [string]$Path, $Body = $null, [int]$Status = 200, [string]$Token = $script:actor) {
    $params = @{Uri="$BaseUrl/api/v1$Path";Method=$Method;SkipHttpErrorCheck=$true;TimeoutSec=20}
    if ($Token) { $params.Headers = @{Authorization="Bearer $Token"} }
    if ($null -ne $Body) { $params.ContentType='application/json'; $params.Body=$Body | ConvertTo-Json -Depth 8 -Compress }
    $response = Invoke-WebRequest @params
    if ([int]$response.StatusCode -ne $Status) { throw "Expected $Status for $Method $Path, got $($response.StatusCode): $($response.Content)" }
    if ($response.Content) { return $response.Content | ConvertFrom-Json -NoEnumerate }
}
$actor = ''
$suffix = [Guid]::NewGuid().ToString('N').Substring(0,10)
$password = 'Check_' + [Guid]::NewGuid().ToString('N')
$account = Call POST '/auth/register' @{login="verify_$suffix";email="verify_$suffix@example.com";password=$password}
$other = Call POST '/auth/register' @{login="verify_${suffix}_b";email="verify_${suffix}_b@example.com";password=$password}
$actor = $account.accessToken
Check ((Call GET '/orders/options').mode -eq 'demo') 'Demo gateway is active; no external operations'
$null = Call GET '/orders' -Status 401 -Token ''
$list = Call POST '/shopping/items' @{name='Мука';amount=0.2;unit='kg'}
$stale = $list.version
$list = Call POST '/shopping/items' @{name='Мука пшеничная';amount=200;unit='g'}
$list = Call POST '/shopping/items' @{name='Нет в учебном ассортименте';amount=1;unit='pc'}
$list = Call POST '/shopping/items' @{name='Рис';amount=200;unit='g'}
$list = Call PATCH "/shopping/items/$($list.items[-1].id)" @{checked=$true}
$details = @{name='Проверка';phone='8 (900) 000-00-00';address='Тестоград, ул. Проверки, 10';requestKey="checkout_$suffix";shoppingVersion=$stale;total=1}
$null = Call POST '/orders' $details 409
$details.shoppingVersion = $list.version
$details.phone = '123'
$null = Call POST '/orders' $details 400
$details.phone = '8 (900) 000-00-00'
$null = Call POST '/orders' $details 409
$details.acceptPartial = $true
$order = Call POST '/orders' $details
Check ($order.items.Count -eq 1 -and $order.items[0].packs -eq 1 -and $order.items[0].amount -eq 400 -and $order.goodsTotal -eq 11500 -and $order.unavailable.Count -eq 1 -and $order.recipient.phone -eq '+79000000000') 'Server prices; unit conversion; bought items excluded; partial order is explicit'
Check ($order.id -match '^[a-f0-9]{8}-[a-f0-9]{4}-7[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$') 'Order ID is UUIDv7'
$path = "/orders/$($order.id)"
Check ((Call POST '/orders' $details).id -eq $order.id) 'Repeated checkout returns same order'
$null = Call GET $path -Status 404 -Token $other.accessToken
$null = Call POST "$path/dispatch" -Status 404 -Token $other.accessToken
Check ((Call GET '/orders' -Token $other.accessToken).Count -eq 0) 'Order history and write access are isolated'
$null = Call POST "$path/payment" -Status 409
$null = Call POST "$path/dispatch" -Status 409
$quote = Call POST "$path/quote"
Check ($quote.deliveryFee -eq 19900 -and $quote.total -eq 31400 -and $quote.quoteValidUntil) 'Delivery fee and final amount are fixed in the quote'
$again = Call POST "$path/quote"
Check (([datetime]$again.quoteValidUntil - [datetime]$quote.quoteValidUntil).Duration().TotalMilliseconds -lt 1) 'Repeating quote preserves the original offer'
$null = Call POST "$path/demo-payment" @{approve=$true} 409
$payment = Call POST "$path/payment"
Check ($payment.paymentStatus -eq 'pending' -and (Call POST "$path/payment").paymentStatus -eq 'pending') 'Payment create and retry use same pending payment'
$null = Call POST "$path/dispatch" -Status 409
$null = Call POST "$path/cancel" -Status 409
$paid = Call POST "$path/demo-payment" @{approve=$true}
Check ($paid.paymentStatus -eq 'succeeded' -and !$paid.dispatchedAt) 'Payment does not automatically request a courier'
$null = Call POST "$path/demo-payment" @{approve=$false} 409
$ship = Call POST "$path/dispatch"
$sameShipment = Call POST "$path/dispatch"
Check ($ship.dispatchedAt -and $sameShipment.dispatchedAt -and ([datetime]$sameShipment.dispatchedAt - [datetime]$ship.dispatchedAt).Duration().TotalMilliseconds -lt 1) 'Repeated dispatch does not create another delivery'
$state = Call POST "$path/sync"
Check ($state.paymentStatus -eq 'succeeded' -and $state.deliveryStatus -in @('performer_lookup','pickuped','delivered_finish')) 'Order status reconciles and persists'
$details.requestKey = "declined_$suffix"
$newOrder = Call POST '/orders' $details
$second = "/orders/$($newOrder.id)"
$null = Call POST "$second/quote"
$null = Call POST "$second/payment"
$declined = Call POST "$second/demo-payment" @{approve=$false}
$null = Call POST "$second/dispatch" -Status 409
Check ($declined.paymentStatus -eq 'canceled' -and (Call POST "$second/cancel").cancelled) 'Declined payment cannot dispatch; draft can be closed'
Check ((Call GET '/orders').Count -eq 2) 'History includes both checkout outcomes'
$spec = Invoke-RestMethod "$BaseUrl/swagger/v1/swagger.json"
$security = $spec.paths.'/api/v1/orders/{id}/dispatch'.post.security
Check ($security.Count -eq 1 -and $null -ne $security[0].PSObject.Properties['Session']) 'Swagger documents session authorization on checkout'
Write-Host "Completed $checks checkout checks."
