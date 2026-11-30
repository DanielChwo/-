#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('Baseline','Legacy','People','Catalog','Scheduling','V1','Upgrade','Recovery','EmailLive','EmailFailure','AliyunMissing')][string] $Suite = 'Baseline',
    [int] $MySqlPort = 33501,
    [int] $ApiPort = 5511,
    [string] $ApiExecutable = '',
    [string] $DesktopSmokeDll = '',
    [switch] $UseApiLocalSettings,
    [switch] $PackagedDesktop
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$runName = 'LessonRelayVerify-' + [Guid]::NewGuid().ToString('N')
$runDir = (New-Item -ItemType Directory -Path (Join-Path $temp $runName)).FullName
$dataDir = Join-Path $runDir 'data'
$mysqlErr = Join-Path $runDir 'mysql.log'
$apiLog = Join-Path $runDir 'api.log'
$apiErr = Join-Path $runDir 'api.err'
$mysql = (Get-Command mysql).Source
$mysqld = (Get-Command mysqld).Source
$dotnet = (Get-Command dotnet).Source
$db = $null
$api = $null
$child = $null
$desktopProbe = $null
$testSettings = $null
$url = "http://127.0.0.1:$ApiPort"
$connOpts = @('--no-defaults','--protocol=tcp','-h','127.0.0.1','-P',"$MySqlPort",'-u','root')
function Start-Api([string] $Path, [bool] $Desktop) {
    if ($Desktop) {
        $env:LESSON_RELAY_API_URL = $url
        return Start-Process -FilePath $Path -PassThru
    }
    $exe = if ([IO.Path]::GetExtension($Path) -eq '.dll') { $dotnet } else { $Path }
    $argsList = @('--urls',$url)
    if ($exe -eq $dotnet) { $argsList = @(('"' + $Path + '"')) + $argsList }
    return Start-Process -FilePath $exe -ArgumentList $argsList -WorkingDirectory (Split-Path $Path -Parent) -WindowStyle Hidden `
        -RedirectStandardOutput $apiLog -RedirectStandardError $apiErr -PassThru
}
function Wait-Api($Process) {
    for ($i = 0; $i -lt 35 -and !$Process.HasExited; $i++) {
        try { if ((Invoke-WebRequest "$url/health" -TimeoutSec 1).StatusCode -eq 200) { return } }
        catch { Start-Sleep -Milliseconds 200 }
    }
    throw 'API did not become ready.'
}
try {
    & $mysqld --no-defaults --initialize-insecure "--datadir=$dataDir" --console
    if ($LASTEXITCODE) { throw 'Isolated MySQL initialization failed.' }
    $db = Start-Process -FilePath $mysqld -ArgumentList @('--no-defaults',"--datadir=$dataDir",'--bind-address=127.0.0.1',"--port=$MySqlPort",'--mysqlx=OFF','--console') `
        -WindowStyle Hidden -RedirectStandardError $mysqlErr -PassThru
    $ready = $false
    for ($i = 0; $i -lt 22 -and !$db.HasExited; $i++) {
        $null = & $mysql @connOpts --connect-timeout=1 -e 'SELECT 1' 2>$null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Milliseconds 150
    }
    if (!$ready) { throw 'Isolated MySQL did not become ready.' }
    & $mysql @connOpts -e 'CREATE DATABASE lesson_relay_verify CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci'
    if ($LASTEXITCODE) { throw 'Test database creation failed.' }
    $env:ConnectionStrings__LessonRelay = "Server=127.0.0.1;Port=$MySqlPort;Database=lesson_relay_verify;User ID=root;SSL Mode=None"
    $env:Database__ServerVersion = '9.4.0'
    $env:Demo__SeedLegacyFixtures = if ($Suite -in 'Legacy','Upgrade') { 'true' } else { 'false' }
    $env:LESSON_RELAY_OPENAI_API_KEY = $null
    $env:LessonRelay__SmsMode = if ($Suite -eq 'AliyunMissing') { 'Aliyun' } else { 'Demo' }
    if ($Suite -eq 'AliyunMissing') {
        $env:ALIBABA_CLOUD_ACCESS_KEY_ID = ' '
        $env:ALIBABA_CLOUD_ACCESS_KEY_SECRET = ' '
        $env:ContactVerification__Aliyun__SignName = '验收签名'
        $env:ContactVerification__Aliyun__TemplateCode = '100001'
    }
    $env:ContactVerification__EmailMode = if ($Suite -in 'EmailLive','EmailFailure') { 'Smtp' } else { 'Demo' }
    $env:ContactVerification__ShowDemoCode = if ($Suite -in 'EmailLive','EmailFailure') { 'false' } else { 'true' }
    if ($Suite -eq 'EmailFailure') { $env:ContactVerification__Smtp__Host = ' ' }
    if (!$ApiExecutable) { $ApiExecutable = Join-Path $repo 'src/LessonRelay.Api/bin/Debug/net10.0/LessonRelay.Api.dll' }
    if ($UseApiLocalSettings) {
        if (!$PackagedDesktop) { throw 'UseApiLocalSettings requires a temporary extracted desktop package.' }
        $settings = Join-Path (Split-Path -Parent (Resolve-Path -LiteralPath $ApiExecutable).Path) '../api/appsettings.Local.json'
        if (Test-Path -LiteralPath $settings) { throw 'The test never replaces an existing API settings file.' }
        @{
            ConnectionStrings = @{ LessonRelay = $env:ConnectionStrings__LessonRelay }
            Database = @{ ServerVersion = $env:Database__ServerVersion }
        } | ConvertTo-Json | Set-Content -LiteralPath $settings
        $testSettings = $settings
        $env:ConnectionStrings__LessonRelay = $null
        $env:Database__ServerVersion = $null
    }

    if ($Suite -eq 'Upgrade') {
        $oldFolder = Join-Path $runDir 'v03'
        Expand-Archive -LiteralPath (Join-Path $repo 'artifacts/LessonRelay-v0.3.0-win-x64.zip') -DestinationPath $oldFolder
        $oldExe = Join-Path $oldFolder 'LessonRelay-v0.3.0-win-x64/api/LessonRelay.Api.exe'
        $api = Start-Api $oldExe $false
        Wait-Api $api
        $old = Invoke-RestMethod "$url/api/auth/login" -Method Post -ContentType application/json -Body '{"username":"admin","password":"RelayDemo!26"}'
        $oldLessons = Invoke-RestMethod "$url/api/lessons" -Headers @{ Authorization = "Bearer $($old.accessToken)" }
        $legacyLesson = $oldLessons | Where-Object subject -eq '英语 · 阅读理解'
        if (!$legacyLesson) { throw 'The V0.3 feedback fixture lesson is missing.' }
        $legacyDay = ([datetime]$legacyLesson.start).ToString('yyyy-MM-dd')
        if ($legacyDay.Substring(0, 7) -in '2026-07','2026-08') { $legacyDay = '2026-06-01' }
        $legacyTeacher = Invoke-RestMethod "$url/api/auth/login" -Method Post -ContentType application/json -Body '{"username":"teacher2","password":"RelayDemo!26"}'
        $legacyHeaders = @{ Authorization = "Bearer $($legacyTeacher.accessToken)" }
        $legacyPath = "$url/api/lessons/$($legacyLesson.lessonId)"
        $legacyAttendance = @{ ScheduleVersion = $legacyLesson.scheduleVersion; ActualDate = $legacyDay; Minutes = 60; Result = 'Held' }
        Invoke-RestMethod "$legacyPath/attendance" -Method Post -Headers $legacyHeaders -ContentType application/json -Body ($legacyAttendance | ConvertTo-Json -Compress) | Out-Null
        $legacyText = 'V0.3 纯文本课堂反馈'
        $legacyFeedback = @{ Content = $legacyText; Performance = '能复述文章要点'; Homework = '复习生词' }
        Invoke-RestMethod "$legacyPath/feedback" -Method Post -Headers $legacyHeaders -ContentType application/json -Body ($legacyFeedback | ConvertTo-Json -Compress) | Out-Null
        Invoke-RestMethod "$legacyPath/feedback/submit" -Method Post -Headers $legacyHeaders | Out-Null
        Stop-Process -Id $api.Id
        $null = $api.WaitForExit(7000)
    }
    if ($Suite -eq 'Recovery') {
        if ($PackagedDesktop -or !$DesktopSmokeDll) { throw 'Recovery requires -DesktopSmokeDll and an external API.' }
        $env:LESSON_RELAY_API_URL = $url
        $env:LESSON_RELAY_RECOVERY_SIGNAL = Join-Path $runDir 'desktop-recovery'
        $smokePath = (Resolve-Path -LiteralPath $DesktopSmokeDll).Path
        $probeArgs = @{
            FilePath = $dotnet
            ArgumentList = ('"' + $smokePath + '"')
            PassThru = $true
            RedirectStandardOutput = (Join-Path $runDir 'desktop.log')
            RedirectStandardError = (Join-Path $runDir 'desktop.err')
        }
        $desktopProbe = Start-Process @probeArgs
        $deadline = [DateTime]::UtcNow.AddSeconds(12)
        while (!(Test-Path -LiteralPath $env:LESSON_RELAY_RECOVERY_SIGNAL)) {
            if ($desktopProbe.HasExited -or [DateTime]::UtcNow -ge $deadline) {
                Get-Content -LiteralPath (Join-Path $runDir 'desktop.err')
                throw 'WPF did not display an offline state.'
            }
            Start-Sleep -Milliseconds 100
        }
    }

    $api = Start-Api (Resolve-Path -LiteralPath $ApiExecutable).Path $PackagedDesktop.IsPresent
    Wait-Api $api

    if ($PackagedDesktop) {
        for ($i = 0; $i -lt 20 -and !$api.MainWindowHandle; $i++) { Start-Sleep -Milliseconds 180; $api.Refresh() }
        if (!$api.MainWindowHandle) { throw 'Packaged WPF window is missing.' }
        $apiPath = (Resolve-Path (Join-Path (Split-Path $ApiExecutable -Parent) '../api/LessonRelay.Api.exe')).Path
        $child = Get-Process -Name LessonRelay.Api -ErrorAction SilentlyContinue | Where-Object Path -eq $apiPath | Select-Object -First 1
        if (!$child) { throw 'Packaged WPF API child is missing.' }
        Write-Host "Packaged WPF $($api.FileVersion) opened. API is ready from saved settings: $UseApiLocalSettings."
    }

    switch ($Suite) {
        'AliyunMissing' { & (Join-Path $repo 'scripts/Verify-People.ps1') -ApiUrl $url -ExpectAliyunUnconfigured }
        'EmailLive' { & (Join-Path $repo 'scripts/Verify-EmailTransport.ps1') -ApiUrl $url }
        'EmailFailure' { & (Join-Path $repo 'scripts/Verify-EmailTransport.ps1') -ApiUrl $url -ExpectFailure }
        'Recovery' {
            Set-Content -LiteralPath ($env:LESSON_RELAY_RECOVERY_SIGNAL + ".online") "API ready"
            if (!$desktopProbe.WaitForExit(20000)) { throw "WPF recovery timed out." }
            Get-Content -LiteralPath (Join-Path $runDir "desktop.log")
            if ($desktopProbe.ExitCode) {
                Get-Content -LiteralPath (Join-Path $runDir "desktop.err")
                throw "WPF recovery failed."
            }
        }
        'Baseline' { & (Join-Path $repo 'scripts/Verify-V03.ps1') -ApiUrl $url -OutputDirectory (Join-Path $repo 'artifacts/baseline-v03') }
        'Legacy' {
            & (Join-Path $repo 'scripts/Verify-Demo.ps1') -ApiUrl $url -OutputDirectory (Join-Path $repo 'artifacts/legacy-verification')
            & (Join-Path $repo 'scripts/Verify-Feedback.ps1') -ApiUrl $url -OutputDirectory (Join-Path $repo 'artifacts/legacy-verification')
        }
        'People' {
            $env:LessonRelayTestMySqlPort = "$MySqlPort"
            & (Join-Path $repo 'scripts/Verify-People.ps1') -ApiUrl $url
        }
        'Catalog' { & (Join-Path $repo 'scripts/Verify-Catalog.ps1') -ApiUrl $url }
        'Scheduling' { & (Join-Path $repo 'scripts/Verify-SchedulingRules.ps1') -ApiUrl $url }
        'V1' {
            $env:LessonRelayTestMySqlPort = "$MySqlPort"
            & (Join-Path $repo 'scripts/Verify-V10.ps1') -ApiUrl $url -DeferAvatarReset
            if ($DesktopSmokeDll) {
                $env:LESSON_RELAY_API_URL = $url
                & $dotnet (Resolve-Path -LiteralPath $DesktopSmokeDll).Path
                if ($LASTEXITCODE) { throw 'WPF control smoke test failed.' }
            }
            if ($PackagedDesktop) {
                $null = $api.CloseMainWindow()
                if (!$api.WaitForExit(10000) -or !$child.WaitForExit(7000)) { throw 'Packaged app did not stop its API.' }
            } else {
                Stop-Process -Id $api.Id
                $null = $api.WaitForExit(7000)
            }
            $api = Start-Api (Resolve-Path -LiteralPath $ApiExecutable).Path $PackagedDesktop.IsPresent
            Wait-Api $api
            & (Join-Path $repo 'scripts/Verify-V10.ps1') -ApiUrl $url -AfterRestart
            if ($PackagedDesktop) {
                $child = Get-Process -Name LessonRelay.Api -ErrorAction SilentlyContinue | Where-Object Path -eq $apiPath | Select-Object -First 1
                if (!$child) { throw 'Restarted WPF API child is missing.' }
            }
        }
        'Upgrade' {
            $session = Invoke-RestMethod "$url/api/auth/login" -Method Post -ContentType application/json -Body '{"username":"admin","password":"RelayDemo!26"}'
            $headers = @{ Authorization = "Bearer $($session.accessToken)" }
            $newLessons = Invoke-RestMethod "$url/api/lessons" -Headers $headers
            if (($newLessons.lessonId -join ',') -ne ($oldLessons.lessonId -join ',')) { throw 'Lesson ID changed.' }
            $preservedFeedback = Invoke-RestMethod "$legacyPath/feedback" -Headers $headers
            if ($preservedFeedback.content -ne $legacyText) { throw 'V0.3 plain-text feedback changed.' }
            & (Join-Path $repo 'scripts/Verify-Demo.ps1') -ApiUrl $url -OutputDirectory (Join-Path $repo 'artifacts/upgrade-v10')
            Write-Host 'V0.3 upgrade verified, including original lesson IDs and historical reports.'
        }
    }
    if ($PackagedDesktop) {
        $null = $api.CloseMainWindow()
        if (!$api.WaitForExit(10000) -or !$child.WaitForExit(7000)) { throw 'Packaged app did not stop its API.' }
    }
} catch {
    foreach ($log in $apiErr,$apiLog,$mysqlErr) {
        if (Test-Path -LiteralPath $log) { Get-Content -Tail 50 -LiteralPath $log }
    }
    throw
} finally {
    if ($desktopProbe -and !$desktopProbe.HasExited) { Stop-Process -Id $desktopProbe.Id }
    if ($api -and !$api.HasExited) { Stop-Process -Id $api.Id; $null = $api.WaitForExit(8000) }
    if ($child -and !$child.HasExited) { Stop-Process -Id $child.Id; $null = $child.WaitForExit(7000) }
    if ($testSettings -and (Test-Path -LiteralPath $testSettings)) { Remove-Item -LiteralPath $testSettings }
    if ($db -and !$db.HasExited) {
        & (Get-Command mysqladmin).Source @connOpts shutdown
        if (!$db.WaitForExit(9000)) { Stop-Process -Id $db.Id; $null = $db.WaitForExit(5000) }
    }
    $resolved = (Resolve-Path -LiteralPath $runDir).Path
    if ((Split-Path $resolved -Parent) -eq $temp -and (Split-Path $resolved -Leaf) -eq $runName) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
