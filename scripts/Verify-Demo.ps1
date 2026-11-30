#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $ApiUrl = 'http://127.0.0.1:5197',
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts')
)

$ErrorActionPreference = 'Stop'
$ApiUrl = $ApiUrl.TrimEnd('/')
$checks = 0

function Assert-That([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
    $script:checks++
}

function Request {
    param([string] $Method, [string] $Path, [hashtable] $Headers = @{}, $Body = $null, [int[]] $Expected = @(200))
    $parameters = @{ Uri = "$ApiUrl$Path"; Method = $Method; Headers = $Headers; SkipHttpErrorCheck = $true }
    if ($null -ne $Body) {
        $parameters.ContentType = 'application/json; charset=utf-8'
        $parameters.Body = ConvertTo-Json -InputObject $Body -Depth 5 -Compress
    }
    $response = Invoke-WebRequest @parameters
    $content = $response.Content
    if ($content -is [byte[]]) { $content = [Text.Encoding]::UTF8.GetString($content) }
    Assert-That ($response.StatusCode -in $Expected) "$Method $Path returned $($response.StatusCode): $content"
    if ($content -and $response.Headers.'Content-Type' -match 'json') {
        ConvertFrom-Json -InputObject $content -NoEnumerate
    }
}

function Sign-In([string] $Username) {
    Request POST /api/auth/login -Body @{ Username = $Username; Password = 'RelayDemo!26' }
}

function Header($Account) { @{ Authorization = "Bearer $($Account.accessToken)" } }
function Time($Value) { $Value.ToString('yyyy-MM-ddTHH:mm:ss') }
function Schedule($StudentId, $TeacherId, $Start, $End, $Subject = 'V0.1 验收课') {
    @{ StudentId = $StudentId; TeacherId = $TeacherId; Start = (Time $Start); End = (Time $End); Subject = $Subject; Location = '实验室 A' }
}

Request GET /health | Out-Null
Request GET /api/lessons -Expected 401
Request POST /api/auth/login -Body @{ Username = 'admin'; Password = 'wrong' } -Expected 401 | Out-Null
$admin = Header (Sign-In admin)
$teacher1 = Sign-In teacher1
$teacher2 = Sign-In teacher2
$first = Header $teacher1
$second = Header $teacher2
Request GET /api/students $second -Expected 403
Request GET "/api/monthly-reports?month=2026-08&teacherId=$($teacher1.userId)" $second -Expected 403 | Out-Null
Request GET '/api/monthly-reports?month=2026-13' $admin -Expected 400 | Out-Null

$demo = Request GET /api/lessons $admin
$cross = $demo | Where-Object Subject -eq '科学 · 实验回顾'
Assert-That ($null -ne $cross) '缺少跨月演示课节'
$crossDetail = Request GET "/api/lessons/$($cross.lessonId)" $admin
Assert-That ($crossDetail.reschedules.Count -eq 2 -and $crossDetail.confirmations.Count -eq 3) '跨月课程历史不完整'
Request GET "/api/lessons/$($cross.lessonId)" $second -Expected 403 | Out-Null

$reports = @{}
foreach ($month in '2026-07', '2026-08') {
    $reports[$month] = Request GET "/api/monthly-reports?month=$month" $admin
}
$july = $reports['2026-07']
$august = $reports['2026-08']
Assert-That (($july.summary | Measure-Object heldCount -Sum).Sum -eq 0) '7 月实际授课应为 0 节'
Assert-That (($august.summary | Measure-Object heldCount -Sum).Sum -eq 1) '8 月实际授课应为 1 节'
Assert-That (($august.summary | Measure-Object heldMinutes -Sum).Sum -eq 90) '8 月实际授课应为 90 分钟'
Assert-That ($july.changes[0].lessonId -eq $cross.lessonId -and $july.changes[0].kind -eq 'Reschedule' -and
    $august.changes[0].lessonId -eq $cross.lessonId -and $august.changes[0].statusText -eq '已批准' -and
    $august.lessons[0].lessonId -eq $cross.lessonId) '跨月报表课节编号不一致'
$ownReport = Request GET '/api/monthly-reports?month=2026-08' $second
Assert-That ($ownReport.summary.Count -eq 1 -and $ownReport.lessons.Count -eq 0) '教师月报范围错误'

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
foreach ($month in '2026-07', '2026-08') {
    $file = Join-Path $OutputDirectory "课有回响-$month-月报.xlsx"
    Invoke-WebRequest "$ApiUrl/api/monthly-reports/export?month=$month" -Headers $admin -OutFile $file
    $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $file).Path)
    try {
        function XmlEntry($Name) {
            $reader = [IO.StreamReader]::new($zip.GetEntry($Name).Open())
            try { [xml] $reader.ReadToEnd() } finally { $reader.Dispose() }
        }
        $workbook = XmlEntry 'xl/workbook.xml'
        $sheetNames = @($workbook.workbook.sheets.sheet | ForEach-Object { $_.name })
        Assert-That (($sheetNames -join ',') -eq '授课汇总,课节明细,请假与改期明细') 'Excel 工作表错误'
        for ($sheetIndex = 1; $sheetIndex -le 3; $sheetIndex++) {
            $sheet = XmlEntry "xl/worksheets/sheet$sheetIndex.xml"
            Assert-That ($null -ne $sheet.worksheet.autoFilter) "Excel 第 $sheetIndex 张表缺少筛选"
        }
        $summaryCells = (XmlEntry 'xl/worksheets/sheet1.xml').worksheet.sheetData.row.c
        $teacherRow = 2 + [Array]::IndexOf(@($reports[$month].summary.teacherId), $teacher1.userId)
        $countCell = $summaryCells | Where-Object r -eq ("D$teacherRow")
        $minutesCell = $summaryCells | Where-Object r -eq ("E$teacherRow")
        $expectedHeld = if ($month -eq '2026-08') { 1 } else { 0 }
        Assert-That ($countCell.v -eq $expectedHeld -and $minutesCell.v -eq (90 * $expectedHeld)) 'Excel 授课汇总与 API 不一致'
        $changeCells = (XmlEntry 'xl/worksheets/sheet3.xml').worksheet.sheetData.row.c
        $lessonCell = $changeCells | Where-Object r -eq 'A2'
        $versionCell = $changeCells | Where-Object r -eq 'S2'
        Assert-That ($lessonCell.v -eq $cross.lessonId -and $versionCell.v -eq $reports[$month].changes[0].appliedVersion) 'Excel 改期课节编号或生效版本有误'
    } finally { $zip.Dispose() }
}

$stamp = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$student = Request POST /api/students $admin @{ Name = "验收学生-$stamp" } -Expected 201
$otherStudent = Request POST /api/students $admin @{ Name = "临时学生-$stamp" } -Expected 201
$updated = Request PUT "/api/students/$($student.id)" $admin @{ Name = $student.name; Notes = '已更新备注' }
Assert-That ($updated.notes -eq '已更新备注') '学生档案更新失败'

$schoolToday = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow, 'Asia/Shanghai').Date
# Spread runs over different future dates to avoid conflicts if re-run on the same demo database.
$start = $schoolToday.AddDays(30 + [Convert]::ToInt32($stamp.Substring(0, 4), 16)).AddHours(10)
$end = $start.AddHours(1)
$lesson = Request POST /api/lessons $admin (Schedule $student.id $teacher1.userId $start $end) -Expected 201
$id = $lesson.lessonId
Request POST /api/lessons $admin (Schedule $otherStudent.id $teacher1.userId $start $end) -Expected 409 | Out-Null
Request POST /api/lessons $admin (Schedule $student.id $teacher2.userId $start $end) -Expected 409 | Out-Null
$adjacent = Request POST /api/lessons $admin (Schedule $otherStudent.id $teacher1.userId $end $end.AddHours(1)) -Expected 201
Request POST "/api/lessons/$id/confirm" $second @{ ScheduleVersion = 1 } -Expected 403 | Out-Null
Request POST "/api/lessons/$id/confirm" $first @{ ScheduleVersion = 1 } -Expected 204
Request POST "/api/lessons/$id/confirm" $first @{ ScheduleVersion = 1 } -Expected 204
$detail = Request GET "/api/lessons/$id" $first
Assert-That ($detail.confirmations.Count -eq 1) '同版本被重复确认'
Request PUT "/api/lessons/$id" $admin @{ ScheduleVersion = 1; Location = '实验室 B' } -Expected 204
Request POST "/api/lessons/$id/confirm" $first @{ ScheduleVersion = 1 } -Expected 409 | Out-Null
Request POST "/api/lessons/$id/confirm" $first @{ ScheduleVersion = 2 } -Expected 204

$target = $start.AddDays(1)
$targetEnd = $end.AddDays(1)
$proposal = Request POST "/api/lessons/$id/reschedules" $admin @{
    ScheduleVersion = 2; NewStart = (Time $target); NewEnd = (Time $targetEnd); Reason = '跨日调课验收'
} -Expected 201
$detail = Request GET "/api/lessons/$id" $first
Assert-That ((Time ([datetime] $detail.lesson.start)) -eq (Time $start)) '待审期间旧排期不应改变'
$approvePath = "/api/reschedules/$($proposal.id)/approve"
Request POST $approvePath $second -Expected 403 | Out-Null
$blocker = Request POST /api/lessons $admin (Schedule $otherStudent.id $teacher1.userId $target $targetEnd) -Expected 201
Request POST $approvePath $first -Expected 409 | Out-Null
Request POST "/api/lessons/$($blocker.lessonId)/cancel" $admin @{ ScheduleVersion = 1 } -Expected 204
Request POST $approvePath $first -Expected 204
Request POST $approvePath $first -Expected 204
$detail = Request GET "/api/lessons/$id" $first
Assert-That ($detail.lesson.scheduleVersion -eq 3 -and $detail.lesson.isConfirmed -and
    (Time ([datetime] $detail.lesson.start)) -eq (Time $target) -and $detail.reschedules[0].appliedVersion -eq 3) '调课生效或新版确认有误'
$rejection = Request POST "/api/lessons/$id/reschedules" $admin @{
    ScheduleVersion = 3; NewStart = (Time $target.AddDays(1)); NewEnd = (Time $targetEnd.AddDays(1)); Reason = '拒绝流程验收'
} -Expected 201
Request POST "/api/reschedules/$($rejection.id)/reject" $first -Expected 204
$detail = Request GET "/api/lessons/$id" $first
Assert-That ($detail.lesson.scheduleVersion -eq 3 -and $detail.reschedules[0].status -eq 'Rejected') '拒绝调课结果有误'
Request DELETE "/api/students/$($student.id)" $admin -Expected 409 | Out-Null

$parallelClient = [Net.Http.HttpClient]::new()
$parallelClient.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::Parse($admin.Authorization)
$parallelStart = $start.AddDays(7)
$parallelEnd = $end.AddDays(7)
$parallelPayloads = @(
    (Schedule $student.id $teacher1.userId $parallelStart $parallelEnd),
    (Schedule $otherStudent.id $teacher1.userId $parallelStart $parallelEnd)
)
try {
    $requests = foreach ($payload in $parallelPayloads) {
        $content = [Net.Http.StringContent]::new(($payload | ConvertTo-Json -Compress), [Text.Encoding]::UTF8, 'application/json')
        $parallelClient.PostAsync("$ApiUrl/api/lessons", $content)
    }
    $responses = @($requests | ForEach-Object { $_.GetAwaiter().GetResult() })
    $codes = @($responses | ForEach-Object { [int] $_.StatusCode } | Sort-Object)
    Assert-That (($codes -join ',') -eq '201,409') '并发创建撞课时应只成功一条'
    $responses | ForEach-Object { $_.Dispose() }
} finally { $parallelClient.Dispose() }

$past = $schoolToday.AddDays(-3 - [Convert]::ToInt32($stamp.Substring(0, 2), 16)).AddHours(8)
if ($past.ToString('yyyy-MM') -in @('2026-07', '2026-08')) { $past = $past.AddMonths(-2) }
$lesson = Request POST /api/lessons $admin (Schedule $student.id $teacher1.userId $past $past.AddHours(1)) -Expected 201
$id = $lesson.lessonId
$feedback = @{ Content = '复习线性方程'; Performance = '能独立解题'; Homework = '完成课后练习' }
Request POST "/api/lessons/$id/feedback" $first $feedback -Expected 409 | Out-Null
Request POST "/api/lessons/$id/attendance" $first @{
    ScheduleVersion = 1; ActualDate = $past.ToString('yyyy-MM-dd'); Minutes = 60; Result = 'Held'
} -Expected 204
Request POST "/api/lessons/$id/feedback" $first $feedback -Expected 201 | Out-Null
Request GET "/api/lessons/$id/feedback" $admin -Expected 404 | Out-Null
Request PUT "/api/lessons/$id/feedback" $first $feedback -Expected 204
Request DELETE "/api/lessons/$id/feedback" $first -Expected 204
Request POST "/api/lessons/$id/feedback" $first $feedback -Expected 201 | Out-Null
Request POST "/api/lessons/$id/feedback/submit" $first -Expected 204
$submitted = Request GET "/api/lessons/$id/feedback" $admin
Assert-That ($submitted.status -eq 'Submitted' -and $submitted.content -eq $feedback.Content) '教务无法查看已提交反馈'
Request DELETE "/api/lessons/$id/feedback" $first -Expected 409 | Out-Null
$deactivated = Request POST "/api/students/$($student.id)/deactivate" $admin
Assert-That (-not $deactivated.isActive) '停用档案未生效'
Request POST /api/lessons $admin (Schedule $student.id $teacher2.userId $start $end) -Expected 409 | Out-Null
$unused = Request POST /api/students $admin @{ Name = "待删除-$stamp" } -Expected 201
Request DELETE "/api/students/$($unused.id)" $admin -Expected 204
Write-Host "通过 $checks 项断言。月报文件位于 $OutputDirectory"
