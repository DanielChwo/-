#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $ApiUrl = 'http://127.0.0.1:5197',
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/v0.3-acceptance'),
    [string] $AdminUsername = 'sysadmin',
    [string] $AdminPassword = 'RelayAdmin!26',
    [switch] $PrepareOnly
)

$ErrorActionPreference = 'Stop'
$ApiUrl = $ApiUrl.TrimEnd('/')
$checks = 0

function Assert-That([bool] $Condition, [string] $Message) {
    if (!$Condition) { throw $Message }
    $script:checks++
}

function Request {
    param([string] $Method, [string] $Path, [hashtable] $Headers = @{}, $Body = $null, [int] $Expected = 200, $Form = $null)
    $options = @{ Uri = "$ApiUrl$Path"; Method = $Method; Headers = $Headers; SkipHttpErrorCheck = $true; TimeoutSec = 50 }
    if ($null -ne $Body) {
        $options.ContentType = 'application/json; charset=utf-8'
        $options.Body = ConvertTo-Json -InputObject $Body -Depth 12 -Compress
    }
    if ($Form) { $options.Form = $Form }
    $response = Invoke-WebRequest @options
    $content = $response.Content
    if ($content -is [byte[]]) { $content = [Text.Encoding]::UTF8.GetString($content) }
    Assert-That ($response.StatusCode -eq $Expected) "$Method $Path returned $($response.StatusCode): $content"
    if ($content -and $response.Headers.'Content-Type' -match 'json') { ConvertFrom-Json -InputObject $content -NoEnumerate }
}

function Token($Person) { @{ Authorization = "Bearer $($Person.accessToken)" } }
function SignIn($Name, $Password) { Request POST /api/auth/login -Body @{ Username = $Name; Password = $Password } }
function Day($Date) { $Date.ToString('yyyy-MM-dd') }
function At($Date, $Time) { "$(Day $Date)T${Time}:00" }
function Window($Path, $Date, $Start, $End, $Token = $staff) {
    Request POST "$Path/availability" $Token @{ Date = (Day $Date); Start = "${Start}:00"; End = "${End}:00" } -Expected 201 | Out-Null
}
function LessonInput($Student, $Teacher, $Date, $Start, $End) {
    @{ StudentId = $Student; TeacherId = $Teacher; Subject = '阅读'; Location = 'V0.3 演示教室'
        Start = (At $Date $Start); End = (At $Date $End) }
}
function MakeAccount($Name, $Label, $Role, $Number) {
    $payload = @{ Name = $Label; Username = $Name; Email = "$Name@lessonrelay.example"; Role = $Role; Password = 'RelaySummer!26' }
    if ($Number) { $payload.TeacherNumber = $Number }
    $created = Request POST /api/people $admin $payload -Expected 201
    Request POST /api/auth/verify-email -Body @{
        Username = $Name; Password = $payload.Password; Code = $created.delivery.demoCode
    } -Expected 204
    SignIn $Name $payload.Password
}

$admin = Token (SignIn $AdminUsername $AdminPassword)
$staff = Token (MakeAccount 'summer-staff' '暑期教务' 'Administrator' '')
$staff2 = Token (MakeAccount 'summer-staff2' '另一位教务' 'Administrator' '')
$teacher = MakeAccount 'summer-teacher' '暑期阅读老师' 'Teacher' 'V03-T01'
$teacherToken = Token $teacher
$tid = $teacher.userId
$otherTeacher = Token (MakeAccount 'summer-other' '权限对照老师' 'Teacher' 'V03-T02')
Request PUT "/api/teachers/$tid" $staff @{ Subjects = @('阅读'); SchedulingNotes = 'V0.3 合成演示' } | Out-Null
Request POST /api/students $admin @{ Name = '权限校验'; StudentNumber = 'DENIED-ADMIN' } -Expected 403 | Out-Null
Request POST /api/students $teacherToken @{ Name = '权限校验'; StudentNumber = 'DENIED-TEACHER' } -Expected 403 | Out-Null

$students = @{}
foreach ($n in 1..31) {
    $number = 'V03-S{0:d2}' -f $n
    $name = if ($n -in @(1, 30)) { '小周' } elseif ($n -eq 31) { '占用时段对照' } else { "合成学员 $n" }
    $students[$n] = Request POST /api/students $staff @{ Name = $name; StudentNumber = $number } -Expected 201
}

$today = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow, 'Asia/Shanghai').Date
$tomorrow = $today.AddDays(1)
$firstWeek = $today.AddDays(7 - (([int] $today.DayOfWeek + 6) % 7))
$firstSlot = $firstWeek.AddDays(3)
$teacherPath = "/api/teachers/$tid"
foreach ($week in 0..2) {
    $day = $firstSlot.AddDays(7 * $week)
    Window $teacherPath $day '08:00' '22:00'
    foreach ($n in (1 + 10 * $week)..(10 + 10 * $week)) {
        $studentPath = "/api/students/$($students[$n].id)"
        if ($week -eq 0 -and $n -le 6) {
            switch ($n) {
                1 { Window $studentPath $day '09:30' '10:30' }
                3 { Window $studentPath $day '08:00' '08:30' }
                4 { Window $studentPath $day '11:00' '12:00' }
                5 { Window $studentPath $day '09:00' '10:00' }
                6 { Window $studentPath $day '10:00' '11:00' }
            }
        } else {
            $begin = [TimeOnly]::new(12 + (($n - 1) % 10), 0)
            Window $studentPath $day ($begin.ToString('HH:mm')) ($begin.AddHours(1).ToString('HH:mm'))
        }
    }
}

Window "/api/students/$($students[31].id)" $firstSlot '11:00' '12:00'
$occupied = Request POST /api/lessons $staff (LessonInput $students[31].id $tid $firstSlot '11:00' '12:00') -Expected 201
$past = $today.AddDays(-1)
Window $teacherPath $past '08:00' '10:00'
Window "/api/students/$($students[1].id)" $past '08:00' '10:00'
$pastLesson = Request POST /api/lessons $staff (LessonInput $students[1].id $tid $past '08:00' '09:00') -Expected 201

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$sample = Join-Path $OutputDirectory '暑期排课需求-30条合成样例.xlsx'
Invoke-WebRequest "$ApiUrl/api/scheduling-requests/import-demo?firstWeek=$(Day $firstWeek)" -Headers $staff -OutFile $sample
Invoke-WebRequest "$ApiUrl/api/scheduling-requests/import-template" -Headers $staff -OutFile (Join-Path $OutputDirectory '排课需求导入模板.xlsx')
$preview = Request POST /api/scheduling-requests/import-preview $staff -Form @{ file = (Get-Item -LiteralPath $sample) }
$valid = @($preview.rows | Where-Object isValid)
$bad = @($preview.rows | Where-Object { !$_.isValid })
Assert-That ($preview.rows.Count -eq 30 -and $valid.Count -eq 29 -and $bad.Count -eq 1 -and
    $bad[0].row -eq 3 -and $bad[0].studentNumber -eq 'V03-S02') 'Excel 预览没有定位缺少时长的第 3 行'

if ($PrepareOnly) {
    Write-Host "已准备合成档案、课表和样例文件。"
    Write-Host "教务 summer-staff、教师 summer-teacher，合成账号密码见脚本。"
    Write-Host "已结束课节编号 $($pastLesson.lessonId)。"
    return
}

$before = Request GET /api/scheduling-requests $staff
Assert-That ($before.Count -eq 0) '预览不应写入排课需求'
$demands = Request POST /api/scheduling-requests/import $staff @{ Rows = @($valid.input) }
Assert-That ($demands.Count -eq 29 -and $demands[0].items.Count -eq 2) '导入或每周课项展开错误'
$ids = @($demands.id)
Request GET /api/schedule-drafts $teacherToken -Expected 403 | Out-Null
Request GET /api/scheduling-requests $teacherToken -Expected 403 | Out-Null

$message = Request POST /api/scheduling-requests/message-preview $staff @{
    Text = '小周下周要上两节阅读，周三来不了，最好下午'; AllowExternal = $false
}
Assert-That ($message.students.Count -eq 2 -and $message.lessonsPerWeek -eq 2 -and !$message.minutes -and
    $message.excludedDays.Count -eq 1 -and $message.excludedDays[0] -in @(3,'Wednesday') -and
    $message.preferAfternoon -and !$message.usedOpenAi) '群消息草稿应保留同名与时长待确认，识别周三和下午'

$comparison = Request POST /api/schedule-drafts/compare $staff @{ RequestIds = $ids }
$baseline = $comparison | Where-Object algorithm -eq 'Baseline'
$optimizer = $comparison | Where-Object algorithm -eq 'OrTools'
Assert-That ($baseline.metrics.conflicts -eq 0 -and $optimizer.metrics.conflicts -eq 0 -and
    $optimizer.metrics.scheduled -gt $baseline.metrics.scheduled) 'OR-Tools 应解决中间时段造成的基线漏排'
$comparison | ConvertTo-Json -Depth 8 | Set-Content -Encoding utf8NoBOM -LiteralPath (Join-Path $OutputDirectory 'baseline-vs-ortools.json')
$draft = Request POST /api/schedule-drafts $staff @{ RequestIds = $ids; Algorithm = 'OrTools'; Title = '暑期 30 条验收' } -Expected 201
Assert-That ($draft.metrics.scheduled -eq $optimizer.metrics.scheduled -and !$draft.publishedAt) '新草案与对比结果不符'
Assert-That (@($draft.items | Where-Object { $_.studentNumber -eq 'V03-S03' -and $_.unscheduledReason -match '短于' }).Count -gt 0) '过窄可用时间未解释'
Assert-That (@($draft.items | Where-Object { $_.studentNumber -eq 'V03-S04' -and $_.unscheduledReason -match '正式课表占用' }).Count -gt 0) '已发布课占用未解释'

$lessonPath = "/api/lessons/$($pastLesson.lessonId)"
$notes = '课堂内容：阅读两段短文；学生表现：能找出中心句；作业：复习生词；下次重点：练习概括段落'
Request POST "$lessonPath/attendance" $teacherToken @{ ScheduleVersion = 1; ActualDate = (Day $past); Minutes = 60; Result = 'Held' } -Expected 204
Request POST "$lessonPath/feedback/suggest" $otherTeacher @{ Text = $notes; AllowExternal = $false } -Expected 403 | Out-Null
$suggestion = Request POST "$lessonPath/feedback/suggest" $teacherToken @{ Text = $notes; AllowExternal = $false }
Assert-That ($suggestion.nextFocus -match '概括段落' -and !$suggestion.usedOpenAi) '反馈建议没有整理下次重点'
Request GET "$lessonPath/feedback" $teacherToken -Expected 404 | Out-Null
Request POST "$lessonPath/feedback" $teacherToken @{
    Content = $suggestion.content; Performance = $suggestion.performance; Homework = $suggestion.homework; NextFocus = $suggestion.nextFocus
} -Expected 201 | Out-Null
Request POST "$lessonPath/feedback/submit" $teacherToken -Expected 204
$savedFeedback = Request GET "$lessonPath/feedback" $staff
Assert-That ($savedFeedback.nextFocus -eq $suggestion.nextFocus) '反馈采用后未通过原提交链路保存'

$draftPath = "/api/schedule-drafts/$($draft.id)"
$selected = $draft.items | Where-Object { $_.start -and $_.studentNumber -eq 'V03-S10' } | Select-Object -First 1
$beforeLock = $draft.version
$draft = Request PATCH "$draftPath/items/$($selected.id)" $staff @{
    Version = $draft.version; Action = 'SetLock'; IsLocked = $true
}
Request PATCH "$draftPath/items/$($selected.id)" $staff @{ Version = $beforeLock; Action = 'Remove' } -Expected 409 | Out-Null
$draft = Request POST "$draftPath/solve" $staff @{ Version = $draft.version; Algorithm = 'OrTools' }
$afterSolve = $draft.items | Where-Object id -eq $selected.id
Assert-That ($afterSolve.isLocked -and $afterSolve.start -eq $selected.start) '重新求解丢失锁定时段'
$dropped = $draft.items | Where-Object { $_.start -and !$_.isLocked } | Select-Object -First 1
$draft = Request PATCH "$draftPath/items/$($dropped.id)" $staff @{ Version = $draft.version; Action = 'Remove' }
Assert-That (!($draft.items | Where-Object id -eq $dropped.id).start) '移出草案后仍占用安排'
$options = Request GET "$draftPath/items/$($dropped.id)/options" $staff
$pick = $options | Select-Object -First 1
Assert-That ($null -ne $pick) '移出后没有候选可添加'
$draft = Request PATCH "$draftPath/items/$($dropped.id)" $staff @{
    Version = $draft.version; Action = 'Assign'; TeacherId = $pick.teacherId; Start = ([datetime]$pick.start).ToString('yyyy-MM-ddTHH:mm:ss')
}

$occupy = $draft.items | Where-Object id -eq $selected.id
$blockPayload = @{
    StudentId = $occupy.studentId; TeacherId = $occupy.teacherId; Subject = '阅读'; Location = '另一个教务已占用'
    Start = ([datetime]$occupy.start).ToString('yyyy-MM-ddTHH:mm:ss'); End = ([datetime]$occupy.end).ToString('yyyy-MM-ddTHH:mm:ss')
}
$blocker = Request POST /api/lessons $staff2 $blockPayload -Expected 201
$beforePublish = Request GET /api/lessons $staff
$failed = Request POST "$draftPath/publish" $staff @{ Version = $draft.version } -Expected 409
Assert-That (@($failed.conflicts | Where-Object draftLessonId -eq $selected.id).Count -eq 1) '发布冲突没有返回受影响草案行'
$afterPublish = Request GET /api/lessons $staff
Assert-That ($beforePublish.Count -eq $afterPublish.Count) '发布冲突导致正式课表写入半批'
Request POST "/api/lessons/$($blocker.lessonId)/cancel" $staff2 @{ ScheduleVersion = 1 } -Expected 204
$recheck = Request POST "$draftPath/recheck" $staff @{ Version = $draft.version }
Assert-That ($recheck.issues.Count -eq 0) '移除抢占后复查不通过'
$published = Request POST "$draftPath/publish" $staff @{ Version = $draft.version }
$repeat = Request POST "$draftPath/publish" $staff @{ Version = $draft.version }
Assert-That ($published.publishedLessonIds.Count -eq $draft.metrics.scheduled -and
    ($repeat.publishedLessonIds -join ',') -eq ($published.publishedLessonIds -join ',')) '重复发布返回了新课节'
$firstPublished = $published.publishedLessonIds[0]
Request GET "/api/lessons/$firstPublished" $otherTeacher -Expected 403 | Out-Null
$detail = Request GET "/api/lessons/$firstPublished" $teacherToken
Request DELETE "/api/lessons/${firstPublished}?scheduleVersion=1" $staff -Expected 409 | Out-Null
Request POST "/api/lessons/$firstPublished/confirm" $teacherToken @{ ScheduleVersion = $detail.lesson.scheduleVersion } -Expected 204
$source = Request GET "/api/scheduling-requests/$($published.items | Where-Object publishedLessonId -eq $firstPublished | Select-Object -ExpandProperty requestId)" $staff
Assert-That (@($source.items | Where-Object publishedLessonId -eq $firstPublished).Count -eq 1) '正式课节没有关联已发布课项'

$month = ([datetime]$detail.lesson.start).ToString('yyyy-MM')
$report = Request GET "/api/monthly-reports?month=$month&teacherId=$tid" $staff
Assert-That (@($report.lessons | Where-Object lessonId -eq $firstPublished).Count -eq 1) '正式草案课节无法在月报回查'
Invoke-WebRequest "$ApiUrl/api/monthly-reports/export?month=$month&teacherId=$tid" -Headers $staff -OutFile (Join-Path $OutputDirectory 'V0.3发布课节月报.xlsx')
$feedbackMonth = $past.ToString('yyyy-MM')
Invoke-WebRequest "$ApiUrl/api/monthly-reports/export?month=$feedbackMonth&teacherId=$tid" -Headers $staff -OutFile (Join-Path $OutputDirectory 'V0.3反馈验收月报.xlsx')
$comparison | ForEach-Object { Write-Host "$($_.algorithm): 已排 $($_.metrics.scheduled), 未排 $($_.metrics.unscheduled), 撞课 $($_.metrics.conflicts), 等待 $($_.metrics.totalWaitingMinutes) 分钟, $($_.metrics.elapsedMs) ms" }
Write-Host "V0.3 通过 $checks 项断言。"
