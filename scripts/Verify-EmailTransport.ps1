#requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string] $ApiUrl, [switch] $ExpectFailure)

$ErrorActionPreference = 'Stop'
$port = ([uri]$ApiUrl).Port
if (([uri]$ApiUrl).Host -ne '127.0.0.1' -or $port -eq 5197) {
    throw 'Use a separate loopback API with a disposable verification database.'
}
$recipient = if ($ExpectFailure) { 'verification-fixture@example.invalid' } else { $env:LESSON_RELAY_SMTP_TEST_RECIPIENT }
if ([string]::IsNullOrWhiteSpace($recipient)) { throw 'Set LESSON_RELAY_SMTP_TEST_RECIPIENT to the authorized test mailbox.' }

function Request([string]$Method, [string]$Path, $Body = $null, [hashtable]$Headers = @{}) {
    $args = @{ Uri = "$ApiUrl$Path"; Method = $Method; Headers = $Headers; TimeoutSec = 26; SkipHttpErrorCheck = $true }
    if ($null -ne $Body) {
        $args.ContentType = 'application/json; charset=utf-8'
        $args.Body = $Body | ConvertTo-Json -Compress
    }
    Invoke-WebRequest @args
}
function Read-Body($Response) {
    if ($Response.Content -is [byte[]]) { return [Text.Encoding]::UTF8.GetString($Response.Content) }
    return $Response.Content
}
$admin = Request POST '/api/auth/login' @{ Username = 'sysadmin'; Password = 'RelayAdmin!26' }
if ($admin.StatusCode -ne 200) { throw 'Disposable test administrator login failed.' }
$headers = @{ Authorization = "Bearer $(((Read-Body $admin) | ConvertFrom-Json).accessToken)" }
$username = 'email-transport-' + [Guid]::NewGuid().ToString('N').Substring(0, 10)
$password = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
$created = Request POST '/api/people' @{ Name = '邮箱投递联调'; Username = $username; Email = $recipient; Role = 'Administrator'; Password = $password } $headers
if ($created.StatusCode -ne 201) { throw "Account fixture creation failed with HTTP $($created.StatusCode)." }
$result = (Read-Body $created) | ConvertFrom-Json
if (!$result.account.userId -or $result.account.emailVerifiedAt -or $result.delivery.demoCode) {
    throw 'Unexpected state or demo-code disclosure from the real delivery adapter.'
}
if (!$ExpectFailure) {
    if (!$result.delivery -or $result.deliveryError) {
        throw "SMTP did not confirm acceptance. $($result.deliveryError)"
    }
    'SMTP 服务器接受了一封验证码邮件。API 未返回验证码，账号等待邮箱核销。'
    return
}
if (!$result.deliveryError -or $result.delivery) { throw 'Provider failure was presented as a successful send.' }
$verify = Request POST '/api/auth/verify-email' @{ Username = $username; Password = $password; Code = '000000' }
if ($verify.StatusCode -ne 400 -or ((Read-Body $verify) | ConvertFrom-Json).title -ne '请先发送验证码。') {
    throw "Failed transport challenge check returned HTTP $($verify.StatusCode), title $((((Read-Body $verify) | ConvertFrom-Json).title))."
}
$resend = Request POST "/api/people/$($result.account.userId)/email/resend" $null $headers
if ($resend.StatusCode -ne 429) { throw 'Failed send evaded the retry window.' }
'邮件失败场景通过：保留待验证账号、作废验证码、重发限时、无演示回显。'
