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
    param([string] $Method, [string] $Path, [hashtable] $Headers = @{}, $Body = $null, [int] $Expected = 200)
    $parameters = @{ Uri = "$ApiUrl$Path"; Method = $Method; Headers = $Headers; SkipHttpErrorCheck = $true }
    if ($null -ne $Body) {
        $parameters.ContentType = 'application/json; charset=utf-8'
        $parameters.Body = ConvertTo-Json -InputObject $Body -Depth 5 -Compress
    }
    $response = Invoke-WebRequest @parameters
    $content = $response.Content
    if ($content -is [byte[]]) { $content = [Text.Encoding]::UTF8.GetString($content) }
    Assert-That ($response.StatusCode -eq $Expected) "$Method $Path returned $($response.StatusCode): $content"
    if ($content -and $response.Headers.'Content-Type' -match 'json') {
        ConvertFrom-Json -InputObject $content -NoEnumerate
    }
}

function DemoSession([string] $Username) {
    Request POST /api/auth/login -Body @{ Username = $Username; Password = 'RelayDemo!26' }
}

function CreateLesson([datetime] $Start) {
    Request POST /api/lessons $academic @{
        StudentId = $student.id
        TeacherId = $teacher.userId
        Subject = 'V0.2 跨月反馈验收'
        Start = $Start.ToString('yyyy-MM-ddTHH:mm:ss')
        End = $Start.AddMinutes(45).ToString('yyyy-MM-ddTHH:mm:ss')
        Location = '演示教室'
    } -Expected 201
}

function MonthReport([string] $Month) {
    Request GET "/api/monthly-reports?month=$Month&teacherId=$($teacher.userId)" $academic
}

function ReadExcelXml($Zip, [string] $Entry) {
    $reader = [IO.StreamReader]::new($Zip.GetEntry($Entry).Open())
    try { [xml] $reader.ReadToEnd() } finally { $reader.Dispose() }
}

function FindExcelRow($Rows, [int] $LessonId) {
    foreach ($row in $Rows) {
        $number = $row.c | Where-Object { $_.r -eq "A$($row.r)" }
        if ([int] $row.r -gt 1 -and $number.v -eq [string] $LessonId) { return $row }
    }
    throw "Excel 未找到课节 $LessonId"
}

$academic = @{ Authorization = "Bearer $((DemoSession admin).accessToken)" }
$teacher = DemoSession teacher1
$own = @{ Authorization = "Bearer $($teacher.accessToken)" }
$other = @{ Authorization = "Bearer $((DemoSession teacher2).accessToken)" }
$schoolNow = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow, 'Asia/Shanghai').DateTime
$currentMonthStart = [datetime]::new($schoolNow.Year, $schoolNow.Month, 1)
$lastMonthStart = $currentMonthStart.AddMonths(-1)
$currentMonth = $currentMonthStart.ToString('yyyy-MM')
$lastMonth = $lastMonthStart.ToString('yyyy-MM')
$lastBaseline = MonthReport $lastMonth
$currentBaseline = MonthReport $currentMonth

$stamp = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$student = Request POST /api/students $academic @{
    Name = "反馈验收-$stamp"; StudentNumber = "F-$stamp"; StudyStatus = 'Enrolled'
} -Expected 201

# 两次课程间隔一日。用不同的分钟偏移避免在重复验收时占用同一个时段。
$lessonTime = $lastMonthStart.AddDays(2 + [Convert]::ToInt32($stamp.Substring(0, 2), 16) % 20)
$lessonTime = $lessonTime.AddMinutes(8 * 60 + 45 * ([Convert]::ToInt32($stamp.Substring(2, 2), 16) % 16))
$lesson = CreateLesson $lessonTime
$next = CreateLesson $lessonTime.AddDays(1)
$id = $lesson.lessonId
$todo = Request GET /api/teacher-workbench/feedback $own
Assert-That (($todo | Where-Object lessonId -eq $id).step -eq 'RegisterAttendance') '已结束课节应进入授课待办'
Request GET "/api/lessons/$($next.lessonId)/feedback/previous" $own -Expected 204 | Out-Null
Request POST "/api/lessons/$id/feedback/deliver" $own -Expected 409 | Out-Null
Request POST "/api/lessons/$id/attendance" $own @{
    ScheduleVersion = $lesson.scheduleVersion
    ActualDate = $lessonTime.ToString('yyyy-MM-dd')
    Minutes = 45
    Result = 'Held'
} -Expected 204 | Out-Null

$feedback = @{ Content = '阅读并复述课文'; Performance = '可以自主归纳重点'; Homework = '准备下一课的讨论提纲' }
$draft = Request POST "/api/lessons/$id/feedback" $own $feedback -Expected 201
Assert-That ($draft.deliveryStatus -eq 'Draft') '草稿状态有误'
Request GET "/api/lessons/$($next.lessonId)/feedback/previous" $own -Expected 204 | Out-Null
Request GET "/api/lessons/$id/feedback" $academic -Expected 404 | Out-Null
$todo = Request GET /api/teacher-workbench/feedback $own
Assert-That (($todo | Where-Object lessonId -eq $id).step -eq 'ContinueDraft') '草稿待办有误'

Request POST "/api/lessons/$id/feedback/submit" $own -Expected 204 | Out-Null
$submitted = Request GET "/api/lessons/$id/feedback" $academic
Assert-That ($submitted.deliveryStatus -eq 'AwaitingDelivery' -and $null -eq $submitted.deliveredAt) '提交反馈应等待发放'
$previous = Request GET "/api/lessons/$($next.lessonId)/feedback/previous" $own
Assert-That ($previous.lessonId -eq $id -and $previous.feedback.content -eq $feedback.Content) '最近同科反馈定位错误'
Request GET "/api/lessons/$($next.lessonId)/feedback/previous" $other -Expected 403 | Out-Null
Request POST "/api/lessons/$id/feedback/deliver" $other -Expected 403 | Out-Null
$todo = Request GET /api/teacher-workbench/feedback $own
Assert-That (($todo | Where-Object lessonId -eq $id).step -eq 'Deliver') '未登记发放的反馈应保留待办'

$delivered = Request POST "/api/lessons/$id/feedback/deliver" $own
$retried = Request POST "/api/lessons/$id/feedback/deliver" $own
Assert-That ($delivered.deliveryStatus -eq 'Delivered' -and $null -ne $delivered.deliveredAt -and
    $delivered.deliveredAt -eq $retried.deliveredAt -and
    $delivered.deliveredBy -eq $teacher.displayName -and $retried.deliveredBy -eq $teacher.displayName) '发放应保留首次经手人与时间'
$visible = Request GET "/api/lessons/$id/feedback" $academic
Assert-That ($visible.deliveryStatus -eq 'Delivered' -and $visible.deliveredAt -eq $delivered.deliveredAt) '教务无法读取发放登记'
$todo = Request GET /api/teacher-workbench/feedback $own
Assert-That ($null -eq ($todo | Where-Object lessonId -eq $id)) '已发放反馈仍在待办列表'

$followUpId = $next.lessonId
Request POST "/api/lessons/$followUpId/leaves" $academic @{
    ScheduleVersion = $next.scheduleVersion
    LeaveAt = $lessonTime.AddDays(1).ToString('yyyy-MM-ddTHH:mm:ss')
    Party = 'Student'
    Disposition = 'Coordinating'
    Reason = '因校内活动请假'
} -Expected 204 | Out-Null
$newStart = $schoolNow.Date.AddDays(3 + [Convert]::ToInt32($stamp.Substring(4, 2), 16) % 12).AddHours(11)
$change = Request POST "/api/lessons/$followUpId/reschedules" $academic @{
    ScheduleVersion = $next.scheduleVersion
    NewStart = $newStart.ToString('yyyy-MM-ddTHH:mm:ss')
    NewEnd = $newStart.AddMinutes(45).ToString('yyyy-MM-ddTHH:mm:ss')
    Reason = '请假后补课'
} -Expected 201
Request POST "/api/reschedules/$($change.id)/approve" $own -Expected 204 | Out-Null

$lastReport = MonthReport $lastMonth
$currentReport = MonthReport $currentMonth
$lastRow = $lastReport.lessons | Where-Object lessonId -eq $id
$currentRow = $currentReport.lessons | Where-Object lessonId -eq $id
Assert-That ($lastRow.belongsToLessonMonth -and -not $lastRow.feedbackDeliveredInMonth -and $lastRow.minutes -eq 45) '上月应归入实际授课'
Assert-That ($currentRow.feedbackDeliveredInMonth -and -not $currentRow.belongsToLessonMonth -and $null -eq $currentRow.minutes) '本月应归入发放且不重复计时'
Assert-That ($lastReport.summary[0].heldCount -eq ($lastBaseline.summary[0].heldCount + 1) -and
    $lastReport.summary[0].heldMinutes -eq ($lastBaseline.summary[0].heldMinutes + 45) -and
    $lastReport.summary[0].feedbackDeliveredCount -eq $lastBaseline.summary[0].feedbackDeliveredCount) '上月汇总有误'
Assert-That ($currentReport.summary[0].heldCount -eq $currentBaseline.summary[0].heldCount -and
    $currentReport.summary[0].heldMinutes -eq $currentBaseline.summary[0].heldMinutes -and
    $currentReport.summary[0].feedbackDeliveredCount -eq ($currentBaseline.summary[0].feedbackDeliveredCount + 1)) '本月汇总有误'
$lastChange = $lastReport.changes | Where-Object { $_.lessonId -eq $followUpId -and $_.kind -eq 'Leave' }
$currentChange = $currentReport.changes | Where-Object { $_.lessonId -eq $followUpId -and $_.kind -eq 'Reschedule' }
Assert-That ($lastChange.party -eq 'Student' -and $lastChange.leaveDisposition -eq 'Coordinating' -and
    $currentChange.rescheduleStatus -eq 'Approved' -and $currentChange.appliedVersion -eq ($next.scheduleVersion + 1)) '请假时间或批准月份入账错误'

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
foreach ($report in $lastReport, $currentReport) {
    $month = $report.month
    $file = Join-Path $OutputDirectory "课有回响-$month-反馈验收.xlsx"
    Invoke-WebRequest "$ApiUrl/api/monthly-reports/export?month=$month&teacherId=$($teacher.userId)" -Headers $academic -OutFile $file
    $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $file).Path)
    try {
        $workbook = ReadExcelXml $zip 'xl/workbook.xml'
        $sheetNames = @($workbook.workbook.sheets.sheet | ForEach-Object { $_.name })
        Assert-That (($sheetNames -join ',') -eq '授课汇总,课节明细,请假与改期明细') 'Excel 工作表错误'
        $summaryCells = (ReadExcelXml $zip 'xl/worksheets/sheet1.xml').worksheet.sheetData.row.c
        Assert-That (($summaryCells | Where-Object r -eq 'D2').v -eq $report.summary[0].heldCount -and
            ($summaryCells | Where-Object r -eq 'E2').v -eq $report.summary[0].heldMinutes -and
            ($summaryCells | Where-Object r -eq 'F2').v -eq $report.summary[0].feedbackDeliveredCount) 'Excel 与月报页汇总不一致'
        $row = FindExcelRow (ReadExcelXml $zip 'xl/worksheets/sheet2.xml').worksheet.sheetData.row $id
        $minutes = ($row.c | Where-Object r -eq "J$($row.r)").v
        Assert-That (($month -eq $lastMonth -and $minutes -eq '45') -or
            ($month -eq $currentMonth -and [string]::IsNullOrEmpty($minutes))) 'Excel 课节明细重复计算授课分钟'
        $changeSheets = (ReadExcelXml $zip 'xl/worksheets/sheet3.xml').worksheet.sheetData.row
        $changeRow = FindExcelRow $changeSheets $followUpId
        $rawTextIndex = [int] ($changeRow.c | Where-Object r -eq "C$($changeRow.r)").v
        $textIndex = @( (ReadExcelXml $zip 'xl/sharedStrings.xml').sst.si )
        $changeKind = $textIndex[$rawTextIndex].t
        Assert-That (($month -eq $lastMonth -and $changeKind -eq '请假') -or
            ($month -eq $currentMonth -and $changeKind -eq '改期')) 'Excel 变更明细与 API 不一致'
    } finally { $zip.Dispose() }
}
Write-Host "通过 $checks 项反馈断言。课节 $id 实际授课计入 $lastMonth，发放计入 $currentMonth。"
