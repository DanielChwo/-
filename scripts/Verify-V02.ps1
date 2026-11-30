#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $ApiUrl = 'http://127.0.0.1:5197',
    [string] $AdminUsername = 'sysadmin',
    [string] $AdminPassword = 'RelayAdmin!26',
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/v0.2-acceptance'),
    [switch] $ExpectEmpty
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
        $parameters.Body = ConvertTo-Json -InputObject $Body -Depth 8 -Compress
    }
    $response = Invoke-WebRequest @parameters
    $content = $response.Content
    if ($content -is [byte[]]) { $content = [Text.Encoding]::UTF8.GetString($content) }
    Assert-That ($response.StatusCode -eq $Expected) "$Method $Path returned $($response.StatusCode): $content"
    if ($content -and $response.Headers.'Content-Type' -match 'json') {
        ConvertFrom-Json -InputObject $content -NoEnumerate
    }
}

function Token($Account) { @{ Authorization = "Bearer $($Account.accessToken)" } }
function SignIn($Name, $Password) { Request POST /api/auth/login -Body @{ Username = $Name; Password = $Password } }
function Time($Date) { $Date.ToString('yyyy-MM-ddTHH:mm:ss') }
function Day($Date) { $Date.ToString('yyyy-MM-dd') }

$tag = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$admin = Token (SignIn $AdminUsername $AdminPassword)
if ($ExpectEmpty) {
    $people = Request GET /api/people $admin
    Assert-That ($people.Count -eq 0) '新库应只含系统管理员'
}

function CreateAccount($Name, $Role, $Number) {
    $password = 'RelayTest!26'
    $request = @{ Username = $Name; Name = $Name; Email = "$Name@lessonrelay.example"; Role = $Role; Password = $password }
    if ($Number) { $request.TeacherNumber = $Number }
    $new = Request POST /api/people $admin $request -Expected 201
    Assert-That ($new.delivery.demoCode -match '^[0-9]{6}$') '演示验证码缺失'
    Request POST /api/auth/verify-email -Body @{
        Username = $Name; Password = $password; Code = $new.delivery.demoCode
    } -Expected 204
    SignIn $Name $password
}

$staff = Token (CreateAccount "academics.$tag" 'Administrator' '')
$teacher = CreateAccount "teacher.$tag" 'Teacher' "T-$tag"
$teacherAuth = Token $teacher
$other = Token (CreateAccount "other.$tag" 'Teacher' "O-$tag")
$tid = $teacher.userId
$subject = '数学'
Request PUT "/api/teachers/$tid" $staff @{ Subjects = @($subject); SchedulingNotes = '验收用' } | Out-Null
$students = @(
    (Request POST /api/students $staff @{ Name = '同名学员'; StudentNumber = "A-$tag" } -Expected 201),
    (Request POST /api/students $staff @{ Name = '同名学员'; StudentNumber = "B-$tag" } -Expected 201)
)
$found = Request GET "/api/students?search=B-$tag" $staff
Assert-That ($found.Count -eq 1 -and $found[0].id -eq $students[1].id) '同名学员无法按编号区分'
$unused = Request POST /api/students $staff @{ Name = '误建档案'; StudentNumber = "X-$tag" } -Expected 201
Request DELETE "/api/students/$($unused.id)" $staff -Expected 204

$today = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow, 'Asia/Shanghai').Date
$tomorrow = $today.AddDays(1)
$rescheduleDay = $tomorrow.AddDays(1)
$past = $today.AddDays(-1)

function CreateWindow($Path, $Date, $Headers) {
    Request POST "$Path/availability" $Headers @{ Date = (Day $Date); Start = '08:00:00'; End = '19:00:00' } -Expected 201
}
foreach ($date in $tomorrow, $rescheduleDay, $past) {
    $owner = if ($date -eq $rescheduleDay) { $teacherAuth } else { $staff }
    CreateWindow "/api/teachers/$tid" $date $owner | Out-Null
    foreach ($student in $students) {
        CreateWindow "/api/students/$($student.id)" $date $staff | Out-Null
    }
}

function CreateLesson($Student, $Start, $Expected = 201) {
    Request POST /api/lessons $staff @{
        StudentId = $Student.id; TeacherId = $tid; Subject = $subject; Location = '教学楼 A'
        Start = (Time $Start); End = (Time $Start.AddHours(1))
    } -Expected $Expected
}

$a = CreateLesson $students[0] $tomorrow.AddHours(9)
$b = CreateLesson $students[1] $tomorrow.AddHours(10)
$c = CreateLesson $students[1] $tomorrow.AddHours(11)
$typo = CreateLesson $students[0] $tomorrow.AddHours(15)
Request DELETE "/api/lessons/$($typo.lessonId)?scheduleVersion=1" $staff -Expected 204
Request POST "/api/people/$tid/deactivate" $admin -Expected 409 | Out-Null
Request POST "/api/students/$($students[1].id)/deactivate" $staff -Expected 409 | Out-Null
$week = Request GET "/api/lessons?weekStart=$(Day $tomorrow)&studentSearch=B-$tag&teacherId=$tid&status=AwaitingConfirmation" $staff
Assert-That ($week.Count -eq 2 -and $week[0].studentNumber -eq "B-$tag") '周课表筛选错误'
$work = Request GET /api/teacher-workbench/schedule $teacherAuth
Assert-That ($work.unconfirmed.Count -eq 3 -and $work.tomorrow -eq (Day $tomorrow)) '明日课表错误'
Request PUT "/api/lessons/$($b.lessonId)" $staff @{ ScheduleVersion = 1; Location = '教学楼 B' } -Expected 204
$batch = Request POST /api/teacher-workbench/schedule/confirm $teacherAuth @{
    Lessons = @($a, $b, $c | ForEach-Object { @{ LessonId = $_.lessonId; ScheduleVersion = $_.scheduleVersion } })
}
Assert-That (@($batch | Where-Object Confirmed).Count -eq 2 -and @($batch | Where-Object { !$_.confirmed })[0].lessonId -eq $b.lessonId) '批量确认应部分成功'
$retry = Request POST /api/teacher-workbench/schedule/confirm $teacherAuth @{
    Lessons = @(@{ LessonId = $b.lessonId; ScheduleVersion = 2 })
}
Assert-That ($retry[0].confirmed) '变更地点后新版确认失败'
Request DELETE "/api/lessons/$($a.lessonId)?scheduleVersion=1" $staff -Expected 409 | Out-Null

$leavePath = "/api/lessons/$($c.lessonId)/leaves"
Request POST $leavePath $staff @{
    ScheduleVersion = 1; LeaveAt = (Time $tomorrow.AddHours(11)); Party = 'Student'; Disposition = 'Coordinating'; Reason = '学员校内活动'
} -Expected 204
CreateLesson $students[0] $tomorrow.AddHours(11) 409 | Out-Null
$changePath = "/api/lessons/$($c.lessonId)/reschedules"
$changeRequest = @{
    ScheduleVersion = 1; NewStart = (Time $rescheduleDay.AddHours(11)); NewEnd = (Time $rescheduleDay.AddHours(12)); Reason = '协调改期'
}
$withdrawn = Request POST $changePath $staff $changeRequest -Expected 201
Request POST "/api/reschedules/$($withdrawn.id)/withdraw" $staff -Expected 204
$proposal = Request POST $changePath $staff $changeRequest -Expected 201
Request POST "/api/reschedules/$($proposal.id)/read" $other -Expected 403 | Out-Null
Request POST "/api/reschedules/$($proposal.id)/read" $teacherAuth -Expected 204
$read = Request GET "/api/lessons/$($c.lessonId)" $teacherAuth
Assert-That ($read.reschedules[0].teacherReadAt -and $read.reschedules[0].status -eq 'Pending') '已读和审批应独立'
Request POST "/api/reschedules/$($proposal.id)/approve" $teacherAuth -Expected 204
$updated = Request GET "/api/lessons/$($c.lessonId)" $staff
Assert-That ($updated.lesson.scheduleVersion -eq 2 -and $updated.lesson.isConfirmed -and !$updated.lesson.isLeavePending -and
    $updated.leaves.Count -eq 1 -and $updated.reschedules[1].status -eq 'Withdrawn') '请假或改期历史不完整'
$mine = Request GET "/api/lessons/$($c.lessonId)" $teacherAuth
Assert-That ($mine.lesson.start -eq $updated.lesson.start) '两端最终排期应一致'

$cancelled = CreateLesson $students[0] $tomorrow.AddHours(13)
$cancelPath = "/api/lessons/$($cancelled.lessonId)"
Request POST "$cancelPath/reschedules" $staff @{
    ScheduleVersion = 1; NewStart = (Time $rescheduleDay.AddHours(13)); NewEnd = (Time $rescheduleDay.AddHours(14)); Reason = '待审时取消验收'
} -Expected 201 | Out-Null
Request POST "$cancelPath/leaves" $staff @{
    ScheduleVersion = 1; LeaveAt = (Time $tomorrow.AddHours(13)); Party = 'Teacher'; Disposition = 'Cancelled'; Reason = '教师请假'
} -Expected 204
$cancelRecord = Request GET $cancelPath $staff
Assert-That ($cancelRecord.lesson.isCancelled -and $cancelRecord.reschedules[0].status -eq 'Cancelled' -and
    $cancelRecord.cancellation.handledAt -and $cancelRecord.cancellation.handledBy) '取消未关闭待审申请或缺少取消审计'
CreateLesson $students[1] $tomorrow.AddHours(13) | Out-Null

$ended = CreateLesson $students[0] $past.AddHours(10)
$endedPath = "/api/lessons/$($ended.lessonId)"
Request POST "$endedPath/attendance" $teacherAuth @{
    ScheduleVersion = 1; ActualDate = (Day $past); Minutes = 60; Result = 'Held'
} -Expected 204
Request POST "$endedPath/feedback" $teacherAuth @{
    Content = '完成例题'; Performance = '独立分析'; Homework = '复习章节'
} -Expected 201 | Out-Null
Request POST "$endedPath/feedback/submit" $teacherAuth -Expected 204
$first = Request POST "$endedPath/feedback/deliver" $teacherAuth
$repeat = Request POST "$endedPath/feedback/deliver" $teacherAuth
Assert-That ($first.deliveredAt -eq $repeat.deliveredAt -and $first.deliveryStatus -eq 'Delivered') '重复发放覆盖首次记录'

$month = $today.ToString('yyyy-MM')
$report = Request GET "/api/monthly-reports?month=$month&teacherId=$tid" $staff
Assert-That ($report.summary[0].feedbackDeliveredCount -eq 1) '月报发放计数错误'
$changeMonths = @($month, $tomorrow.ToString('yyyy-MM') | Select-Object -Unique)
foreach ($reportMonth in $changeMonths) {
    $extra = Request GET "/api/monthly-reports?month=$reportMonth&teacherId=$tid" $staff
    if ($reportMonth -eq $tomorrow.ToString('yyyy-MM')) {
        Assert-That (@($extra.changes | Where-Object { $_.kind -eq 'Leave' -and $_.lessonId -eq $c.lessonId }).Count -eq 1) '月报缺请假记录'
    }
    if ($reportMonth -eq $month) {
        Assert-That (@($extra.changes | Where-Object { $_.rescheduleStatus -eq 'Approved' -and $_.lessonId -eq $c.lessonId }).Count -eq 1) '月报缺生效改期'
    }
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
Invoke-WebRequest "$ApiUrl/api/monthly-reports/export?month=$month&teacherId=$tid" -Headers $staff -OutFile (Join-Path $OutputDirectory "课有回响-$month-完整流程验收.xlsx")
Write-Host "V0.2 完整流程通过 $checks 项断言。"
