#requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$apiFolder = Join-Path $PSScriptRoot 'api'
$settingsPath = Join-Path $apiFolder 'appsettings.Local.json'
$wpf = Join-Path $PSScriptRoot 'wpf/LessonRelay.Wpf.exe'
$mysql = Join-Path $env:USERPROFILE 'Desktop/mysql-9.4.0-winx64/bin/mysql.exe'
if (!(Test-Path -LiteralPath $wpf) -or !(Test-Path -LiteralPath $settingsPath) -or !(Test-Path -LiteralPath $mysql)) {
    throw '请在已保存短信配置的课有回响目录运行，确认桌面上的 MySQL 目录仍在。'
}

$settings = Get-Content -Raw -Encoding UTF8 -LiteralPath $settingsPath | ConvertFrom-Json
$dbUser = (Read-Host 'MySQL 用户名（直接回车使用 root）').Trim()
if (!$dbUser) { $dbUser = 'root' }
$protected = Read-Host '请输入现有 MySQL 密码' -AsSecureString
try { $password = [Net.NetworkCredential]::new('', $protected).Password }
finally { $protected.Dispose() }

$previousMysqlPassword = $env:MYSQL_PWD
try {
    $env:MYSQL_PWD = $password
    & $mysql --no-defaults --protocol=TCP --host=127.0.0.1 --port=3306 --connect-timeout=5 "--user=$dbUser" --database=lesson_relay --batch --skip-column-names --execute 'SELECT 1' | Out-Null
    $exitCode = $LASTEXITCODE
} finally { $env:MYSQL_PWD = $previousMysqlPassword }
if ($exitCode -ne 0) {
    throw '没有连上旧数据库。原配置已保留，请核对 MySQL 用户名、密码和上方错误。'
}

$connection = [Data.Common.DbConnectionStringBuilder]::new()
$connection['Server'] = '127.0.0.1'
$connection['Port'] = 3306
$connection['Database'] = 'lesson_relay'
$connection['User ID'] = $dbUser
$connection['Password'] = $password
$settings | Add-Member NoteProperty ConnectionStrings ([pscustomobject]@{}) -ErrorAction SilentlyContinue
$settings.ConnectionStrings | Add-Member NoteProperty LessonRelay $connection.ConnectionString -Force
$settings | Add-Member NoteProperty Database ([pscustomobject]@{}) -ErrorAction SilentlyContinue
$settings.Database | Add-Member NoteProperty ServerVersion '9.4.0' -Force
$tempFile = "$settingsPath.$([guid]::NewGuid().ToString('N')).tmp"
try {
    $settings | ConvertTo-Json -Depth 64 | Set-Content -LiteralPath $tempFile -Encoding UTF8
    [IO.File]::Replace($tempFile, $settingsPath, [NullString]::Value)
} finally {
    if (Test-Path -LiteralPath $tempFile) { Remove-Item -LiteralPath $tempFile }
}
Write-Host '原 lesson_relay 数据库已连接，短信配置已保留。'

if (Get-Process -Name LessonRelay.Wpf -ErrorAction SilentlyContinue) {
    Write-Host '检测到课有回响窗口仍在运行，请先保存并关闭后再启动新版。'
    exit 0
}

$oldApi = Join-Path (Split-Path $PSScriptRoot -Parent) 'LessonRelay-v1.2.0-win-x64/api/LessonRelay.Api.exe'
$listeners = @(Get-NetTCPConnection -LocalPort 5197 -State Listen -ErrorAction SilentlyContinue)
foreach ($listener in ($listeners | Sort-Object OwningProcess -Unique)) {
    $ownerProcess = Get-Process -Id $listener.OwningProcess -ErrorAction SilentlyContinue
    if (!$ownerProcess) { continue }
    if ($ownerProcess.Path -ne $oldApi) {
        Write-Host '5197 已有其他进程监听，请确认后再打开课有回响。'
        exit 0
    }
    Stop-Process -Id $ownerProcess.Id
    $null = $ownerProcess.WaitForExit(5000)
}

foreach ($name in 'ALIBABA_CLOUD_ACCESS_KEY_ID', 'ALIBABA_CLOUD_ACCESS_KEY_SECRET') {
    $saved = [Environment]::GetEnvironmentVariable($name, 'User')
    if ($saved) { [Environment]::SetEnvironmentVariable($name, $saved, 'Process') }
}
Start-Process -FilePath $wpf -WorkingDirectory (Split-Path $wpf -Parent)
