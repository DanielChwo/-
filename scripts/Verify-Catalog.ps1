#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $ApiUrl = 'http://127.0.0.1:5197',
    [string] $AdminUsername = 'sysadmin',
    [string] $AdminPassword = 'RelayAdmin!26'
)

$ErrorActionPreference = 'Stop'
$ApiUrl = $ApiUrl.TrimEnd('/')
$checks = 0

function Assert-That([bool] $Condition, [string] $Failure) {
    if (!$Condition) { throw $Failure }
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

function Header($Account) { @{ Authorization = "Bearer $($Account.accessToken)" } }

function New-Person([string] $Username, [string] $Role, [string] $TeacherNumber) {
    $password = 'RelayCatalog!26'
    $request = @{ Name = $Username; Username = $Username; Email = "$Username@lessonrelay.example"; Role = $Role; Password = $password }
    if ($TeacherNumber) { $request.TeacherNumber = $TeacherNumber }
    $person = Request POST /api/people $admin $request -Expected 201
    Assert-That ($person.delivery.demoCode -match '^[0-9]{6}$') '请开启演示验证码'
    Request POST /api/auth/verify-email -Body @{
        Username = $Username; Password = $password; Code = $person.delivery.demoCode
    } -Expected 204
    Request POST /api/auth/login -Body @{ Username = $Username; Password = $password }
}

function Window($Day, $Start, $End) { @{ Date = $Day.ToString('yyyy-MM-dd'); Start = $Start; End = $End } }

$adminAccount = Request POST /api/auth/login -Body @{ Username = $AdminUsername; Password = $AdminPassword }
$admin = Header $adminAccount
$tag = [Guid]::NewGuid().ToString('N').Substring(0, 10)
$staff = Header (New-Person "staff.$tag" 'Administrator' '')
$teacher = New-Person "teach.$tag" 'Teacher' "T-$tag"
$teacherAuth = Header $teacher
$another = New-Person "other.$tag" 'Teacher' "OTHER-$tag"
$anotherAuth = Header $another

$teacherId = $teacher.userId
$profile = Request GET "/api/teachers/$teacherId" $teacherAuth
Assert-That ($profile.teacherNumber -eq "T-$tag" -and !$profile.isSchedulable) '新教师档案或初始可排课状态错误'
Request GET "/api/teachers/$teacherId" $anotherAuth -Expected 403 | Out-Null
Request PUT "/api/teachers/$teacherId" $teacherAuth @{ Subjects = @('跨日课程') } -Expected 403 | Out-Null
Request PUT "/api/teachers/$teacherId" $staff @{ Subjects = @('跨日课程'); SchedulingNotes = '跨零点可连续排课' } | Out-Null
$matchingTeacher = Request GET "/api/teachers?schedulableOnly=true&search=T-$tag" $staff
Assert-That ($matchingTeacher.Count -eq 1 -and $matchingTeacher[0].id -eq $teacherId) '可排课教师编号筛选失败'

$firstNumber = "S1-$tag"
$secondNumber = "S2-$tag"
$first = Request POST /api/students $staff @{ Name = '同名学员'; StudentNumber = $firstNumber } -Expected 201
$second = Request POST /api/students $staff @{ Name = '同名学员'; StudentNumber = $secondNumber } -Expected 201
Request POST /api/students $staff @{ Name = '重复编号'; StudentNumber = $firstNumber } -Expected 409 | Out-Null
$matchingStudent = Request GET "/api/students?search=$secondNumber" $staff
Assert-That ($matchingStudent.Count -eq 1 -and $matchingStudent[0].id -eq $second.id) '同名编号定位失败'
Request DELETE "/api/students/$($first.id)" $staff -Expected 204
$studentId = $second.id

$schoolDate = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow, 'Asia/Shanghai').Date
$firstDay = $schoolDate.AddDays(2)
$secondDay = $firstDay.AddDays(1)
$studentPath = "/api/students/$studentId/availability"
$teacherPath = "/api/teachers/$teacherId/availability"
$startWindow = Window $firstDay '23:00:00' '00:00:00'
$endWindow = Window $secondDay '00:00:00' '01:00:00'

Request POST $studentPath $staff $startWindow -Expected 201 | Out-Null
Request POST $studentPath $staff $endWindow -Expected 201 | Out-Null
Request POST $studentPath $staff (Window $firstDay '11:00:00' '12:00:00') -Expected 201 | Out-Null
Request POST $studentPath $teacherAuth $startWindow -Expected 403 | Out-Null
Request POST $teacherPath $anotherAuth $startWindow -Expected 403 | Out-Null
Request POST $teacherPath $teacherAuth $startWindow -Expected 201 | Out-Null
$lateWindow = Request POST $teacherPath $teacherAuth $endWindow -Expected 201
$week = $firstDay.ToString('yyyy-MM-dd')
$teacherWindows = Request GET "${teacherPath}?weekStart=$week" $teacherAuth
Assert-That ($teacherWindows.Count -eq 2) '教师查询本周可用时段失败'

$lessonRequest = @{
    StudentId = $studentId; TeacherId = $teacherId; Subject = '超出范围的科目'; Location = '测试教室'
    Start = $firstDay.AddHours(23).AddMinutes(30).ToString('yyyy-MM-ddTHH:mm:ss')
    End = $secondDay.AddMinutes(30).ToString('yyyy-MM-ddTHH:mm:ss')
}
Request POST /api/lessons $staff $lessonRequest -Expected 409 | Out-Null
$lessonRequest.Subject = '跨日课程'
$lesson = Request POST /api/lessons $staff $lessonRequest -Expected 201
Assert-That ($lesson.studentId -eq $studentId -and !$lesson.availabilityMismatch) '跨日首尾相接可用窗口应覆盖完整课程'

$studentWindows = Request GET "${studentPath}?weekStart=$week" $teacherAuth
Assert-That ($studentWindows.Count -eq 2) '教师应仅查看本人课节涉及的学员时段'
Request GET $studentPath $anotherAuth -Expected 403 | Out-Null

$deactivateBlock = Request POST "/api/students/$studentId/deactivate" $staff -Expected 409
Assert-That ($deactivateBlock.title.Contains("#$($lesson.lessonId)")) '停用失败应提供具体课节'
$editBlock = Request PUT "/api/students/$studentId" $staff @{
    Name = '编辑后'; StudentNumber = $secondNumber; StudyStatus = 'Paused'
} -Expected 409
Assert-That ($editBlock.title.Contains("#$($lesson.lessonId)")) '暂停就读前应处理未来课节'

$shift = Window $secondDay '00:31:00' '01:00:00'
$preview = Request POST "$teacherPath/preview" $teacherAuth @{ SlotId = $lateWindow.id; Replacement = $shift }
Assert-That ($preview.Count -eq 1 -and $preview[0].lessonId -eq $lesson.lessonId) '教师修改时段影响预览错误'
$change = Request PUT "$teacherPath/$($lateWindow.id)" $teacherAuth $shift
Assert-That ($change.affectedLessons.Count -eq 1) '保存后应返回受影响课节'
$lessonDetail = Request GET "/api/lessons/$($lesson.lessonId)" $staff
Assert-That ($lessonDetail.lesson.availabilityMismatch -and !$lessonDetail.lesson.isCancelled) '窗口调整后课节应保留并标记不一致'
Request PUT "$teacherPath/$($lateWindow.id)" $teacherAuth $endWindow | Out-Null
$restored = Request GET "/api/lessons/$($lesson.lessonId)" $staff
Assert-That (!$restored.lesson.availabilityMismatch) '恢复可用时段后应清除标记'

Request POST "/api/lessons/$($lesson.lessonId)/cancel" $staff @{ ScheduleVersion = 1 } -Expected 204
Request POST "/api/students/$studentId/deactivate" $staff | Out-Null
$hidden = Request GET "/api/students?schedulableOnly=true&search=$secondNumber" $staff
Assert-That ($hidden.Count -eq 0) '停用学员不得出现在新建课选择器'
Request POST "/api/students/$studentId/restore" $staff | Out-Null
$restoredStudent = Request GET "/api/students?schedulableOnly=true&search=$secondNumber" $staff
Assert-That ($restoredStudent.Count -eq 1 -and $restoredStudent[0].id -eq $studentId) '恢复学员时应沿用原档案编号'
$history = Request GET "/api/students/$studentId/lessons" $staff
Assert-That ($history.Count -eq 1 -and $history[0].isCancelled) '停用或恢复后应保留历史课节'
Write-Host "基础档案与可用时段通过 $checks 项断言。"
