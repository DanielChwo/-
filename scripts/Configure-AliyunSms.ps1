#requires -Version 5.1
[CmdletBinding()]
param([switch] $Check, [switch] $ReplaceKey)

$ErrorActionPreference = 'Stop'
$apiFolder = Join-Path $PSScriptRoot 'api'
if (!(Test-Path -LiteralPath (Join-Path $apiFolder 'LessonRelay.Api.exe'))) {
    throw '请在解压后的课有回响发布目录运行此脚本。'
}

$settingsPath = Join-Path $apiFolder 'appsettings.Local.json'
function ConvertTo-SettingsValue($Value) {
    if ($Value -is [System.Management.Automation.PSCustomObject]) {
        $result = @{}
        foreach ($property in $Value.PSObject.Properties) {
            $result[$property.Name] = ConvertTo-SettingsValue $property.Value
        }
        return $result
    }
    if ($Value -is [array]) {
        $items = foreach ($item in $Value) { ,(ConvertTo-SettingsValue $item) }
        return ,@($items)
    }
    return ,$Value
}
$settings = if (Test-Path -LiteralPath $settingsPath) {
    ConvertTo-SettingsValue (Get-Content -Raw -Encoding UTF8 -LiteralPath $settingsPath | ConvertFrom-Json)
} else { @{} }
if ($settings -isnot [System.Collections.IDictionary]) {
    throw 'api\appsettings.Local.json 应为一个 JSON 对象，请检查原配置。'
}

$credentialNames = @{
    'ALIBABA_CLOUD_ACCESS_KEY_ID' = 'AccessKey ID'
    'ALIBABA_CLOUD_ACCESS_KEY_SECRET' = 'AccessKey Secret'
}
function Get-StoredVariable([string] $Name) {
    $value = [Environment]::GetEnvironmentVariable($Name, 'User')
    if (!$value) { $value = [Environment]::GetEnvironmentVariable($Name, 'Machine') }
    $value
}
function Read-Required([string] $Label, [string] $Existing = '', [switch] $Secret) {
    while ($true) {
        $prompt = if ($Existing) { "$Label（回车保留 $Existing）" } else { $Label }
        if ($Secret) {
            $protected = Read-Host $prompt -AsSecureString
            try { $value = [Net.NetworkCredential]::new('', $protected).Password.Trim() }
            finally { $protected.Dispose() }
        } else { $value = (Read-Host $prompt).Trim() }
        if ($value) { return $value }
        if ($Existing) { return $Existing }
        Write-Host '此项需要填写。'
    }
}

if (!$Check) {
    if (!$settings['LessonRelay']) { $settings['LessonRelay'] = @{} }
    if (!$settings['ContactVerification']) { $settings['ContactVerification'] = @{} }
    if (!$settings['ContactVerification']['Aliyun']) { $settings['ContactVerification']['Aliyun'] = @{} }
    $aliyun = $settings['ContactVerification']['Aliyun']
    $aliyun['SignName'] = Read-Required '控制台当前可用的赠送签名' $aliyun['SignName']
    $aliyun['TemplateCode'] = Read-Required '控制台显示的模板编号' $aliyun['TemplateCode']
    $settings['LessonRelay']['SmsMode'] = 'Aliyun'

    $newValues = @{}
    foreach ($name in ($credentialNames.Keys | Sort-Object)) {
        if (!$ReplaceKey -and (Get-StoredVariable $name)) { continue }
        $value = if (!$ReplaceKey) { [Environment]::GetEnvironmentVariable($name, 'Process') }
        if ([string]::IsNullOrWhiteSpace($value)) { $value = Read-Required $credentialNames[$name] -Secret }
        $newValues[$name] = $value
    }
    foreach ($name in $newValues.Keys) {
        [Environment]::SetEnvironmentVariable($name, $newValues[$name], 'User')
    }

    $tempFile = "$settingsPath.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        $settings | ConvertTo-Json -Depth 64 | Set-Content -LiteralPath $tempFile -Encoding utf8
        if (Test-Path -LiteralPath $settingsPath) {
            [IO.File]::Replace($tempFile, $settingsPath, [NullString]::Value)
        } else { [IO.File]::Move($tempFile, $settingsPath) }
    } finally {
        if (Test-Path -LiteralPath $tempFile) { Remove-Item -LiteralPath $tempFile }
    }
    Write-Host '已保存短信配置。关闭旧版客户端和 API，再重新打开课有回响。'
}

$aliyun = $settings.ContactVerification.Aliyun
$savedMode = $settings.LessonRelay.SmsMode
$missing = @($credentialNames.Keys | Where-Object { !(Get-StoredVariable $_) })
$base = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $apiFolder 'appsettings.json') | ConvertFrom-Json
if ($savedMode -ne 'Aliyun' -or !$aliyun.SignName -or !$aliyun.TemplateCode) {
    Write-Host '未找到已保存的阿里云短信模式、签名或模板。'
} else { Write-Host '已保存阿里云短信模式、签名和模板。' }
if ($missing.Count) { Write-Host "Windows 缺少已保存的密钥变量 $($missing -join ', ')" }
else { Write-Host 'Windows 已保存两项 AccessKey 变量。' }
if (!$settings.ConnectionStrings.LessonRelay -and !$base.ConnectionStrings.LessonRelay -and
    !(Get-StoredVariable 'ConnectionStrings__LessonRelay') -and !$env:ConnectionStrings__LessonRelay) {
    Write-Host '未找到 MySQL 连接配置。API 启动前还需在 api\appsettings.Local.json 填入原数据库连接。'
}
if ($env:LessonRelay__SmsMode -and $env:LessonRelay__SmsMode -ne 'Aliyun') {
    Write-Host '当前终端的 LessonRelay__SmsMode 会覆盖文件配置。请从新终端重新启动并清理冲突的变量。'
}
Write-Host '此检查只读取本机配置。真实送达可在阿里云短信认证的发送记录中核对。'
