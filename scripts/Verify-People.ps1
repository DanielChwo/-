#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $ApiUrl = 'http://127.0.0.1:5197',
    [string] $AdminUsername = 'sysadmin',
    [string] $AdminPassword = 'RelayAdmin!26',
    [switch] $ExpectAliyunUnconfigured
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

function Header($Account) { @{ Authorization = "Bearer $($Account.accessToken)" } }

function Verify-Account($Request, $Delivery) {
    Assert-That ($Delivery.demoCode -match '^[0-9]{6}$') '请在联调实例开启演示验证码'
    Request POST /api/auth/verify-email -Body @{
        Username = $Request.Username; Password = $Request.Password; Code = $Delivery.demoCode
    } -Expected 204
}

function Sign-In($Request, [int] $Expected = 200) {
    Request POST /api/auth/login -Body @{ Username = $Request.Username; Password = $Request.Password } -Expected $Expected
}

$admin = Header (Sign-In @{ Username = $AdminUsername; Password = $AdminPassword })
Request GET /api/lessons $admin -Expected 403
Request GET /api/students $admin -Expected 403
Request GET '/api/monthly-reports?month=2026-08' $admin -Expected 403

$tag = [Guid]::NewGuid().ToString('N').Substring(0, 10)
$password = 'RelayPeople!26'
$teacherRequest = @{
    Name = '验收同名老师'; Username = "teach.$tag"; Email = "teach.$tag@lessonrelay.example"
    Role = 'Teacher'; TeacherNumber = "T-$tag"; Password = $password
}
$teacherCreated = Request POST /api/people $admin $teacherRequest -Expected 201
$teacherId = $teacherCreated.account.userId
Assert-That ($teacherCreated.account.teacherNumber -eq $teacherRequest.TeacherNumber -and
    $null -eq $teacherCreated.account.emailVerifiedAt) '教师档案初始化或验证状态错误'
Request POST /api/people $admin $teacherRequest -Expected 409 | Out-Null
Request POST "/api/people/$teacherId/email/resend" $admin -Expected 429 | Out-Null
Sign-In $teacherRequest 403 | Out-Null
$emailCredentials = @{ Username = $teacherRequest.Username; Password = $password }
Request POST /api/auth/email/send -Body @{ Username = $teacherRequest.Username; Password = 'incorrect-password' } -Expected 401 | Out-Null
Request POST /api/auth/email/send -Body @{ Username = "missing.$tag"; Password = $password } -Expected 401 | Out-Null
Request POST /api/auth/email/send -Body $emailCredentials -Expected 429 | Out-Null

$delivery = $teacherCreated.delivery
# Only the isolated runner can advance a challenge without waiting through the cooldown.
$testPort = 0
if ([int]::TryParse($env:LessonRelayTestMySqlPort, [ref]$testPort) -and $testPort -ge 33500 -and
    ([uri]$ApiUrl).Host -eq '127.0.0.1') {
    & mysql --no-defaults --protocol=tcp -h 127.0.0.1 -P "$testPort" -u root lesson_relay_verify -e "UPDATE ContactChallenges SET SentAt=DATE_SUB(SentAt,INTERVAL 61 SECOND) WHERE AccountId=$teacherId AND Kind=0"
    if ($LASTEXITCODE) { throw 'Could not advance the isolated email fixture.' }
    $delivery = Request POST /api/auth/email/send -Body ($emailCredentials + @{ Email = "other.$tag@lessonrelay.example" })
    Assert-That ($delivery.target -eq $teacherRequest.Email -and $delivery.demoCode -ne $teacherCreated.delivery.demoCode -and
        ([datetime]$delivery.expiresAt - [datetime]$delivery.sentAt).TotalMinutes -eq 5 -and
        ([datetime]$delivery.resendAt - [datetime]$delivery.sentAt).TotalSeconds -eq 60) '自助重发的收件地址或验证码策略不正确'
    Request POST "/api/people/$teacherId/email/resend" $admin -Expected 429 | Out-Null
    Request POST /api/auth/verify-email -Body ($emailCredentials + @{ Code = $teacherCreated.delivery.demoCode }) -Expected 400 | Out-Null
}
Verify-Account $teacherRequest $delivery
Request POST /api/auth/email/send -Body $emailCredentials -Expected 409 | Out-Null

$staffRequest = @{
    Name = '验收教务'; Username = "staff.$tag"; Email = "staff.$tag@lessonrelay.example"
    Role = 'Administrator'; Password = $password
}
$staff = Request POST /api/people $admin $staffRequest -Expected 201
$staffId = $staff.account.userId
Verify-Account $staffRequest $staff.delivery
$academic = Header (Sign-In $staffRequest)
$firstTeacherSession = Header (Sign-In $teacherRequest)
Request GET /api/people $academic -Expected 403
Request GET /api/people $firstTeacherSession -Expected 403
$profile = Request GET /api/me $firstTeacherSession
Assert-That ($profile.emailVerifiedAt -and $profile.teacherNumber -eq $teacherRequest.TeacherNumber) '教师本人账号信息缺失'
$rows = Request GET "/api/people?role=Teacher&status=enabled&search=$($teacherRequest.TeacherNumber)" $admin
Assert-That ($rows.Count -eq 1 -and $rows[0].userId -eq $teacherId) '管理员筛选教师编号失败'

$duplicate = $teacherRequest.Clone()
$duplicate.Username = "other.$tag"
$duplicate.TeacherNumber = "OTHER-$tag"
Request POST /api/people $admin $duplicate -Expected 409 | Out-Null
$duplicate.Email = "other.$tag@lessonrelay.example"
$duplicate.TeacherNumber = $teacherRequest.TeacherNumber
Request POST /api/people $admin $duplicate -Expected 409 | Out-Null

$firstNumber = '139' + (Get-Random -Minimum 10000000 -Maximum 99999999)
if ($ExpectAliyunUnconfigured) {
    $failure = Request POST /api/me/phone/send $firstTeacherSession @{ Phone = $firstNumber } -Expected 503
    Assert-That ($failure.title -match '阿里云短信服务尚未配置' -and $null -eq $failure.demoCode) '阿里云缺配置时未返回明确错误'
    $rejected = Request POST /api/me/phone/verify $firstTeacherSession @{ Code = '123456' } -Expected 400
    Assert-That ($rejected.title -match '请先发送') '发送失败的验证码没有作废'
    Write-Host "阿里云缺配置时拒绝发送、无演示回显并作废挑战。通过 $checks 项断言。"
    return
}
$phoneDelivery = Request POST /api/me/phone/send $firstTeacherSession @{ Phone = $firstNumber }
Assert-That ($phoneDelivery.demoCode -match '^[0-9]{6}$' -and
    (([datetime] $phoneDelivery.expiresAt) - ([datetime] $phoneDelivery.sentAt)).TotalMinutes -eq 5 -and
    (([datetime] $phoneDelivery.resendAt) - ([datetime] $phoneDelivery.sentAt)).TotalSeconds -eq 60) '短信验证码格式或时间约束错误'
Request POST /api/me/phone/send $firstTeacherSession @{ Phone = $firstNumber } -Expected 429 | Out-Null
$wrong = if ($phoneDelivery.demoCode -eq '000000') { '111111' } else { '000000' }
1..5 | ForEach-Object { Request POST /api/me/phone/verify $firstTeacherSession @{ Code = $wrong } -Expected 400 | Out-Null }
$locked = Request POST /api/me/phone/verify $firstTeacherSession @{ Code = $phoneDelivery.demoCode } -Expected 400
Assert-That ($locked.title -match '5 次') '第五次错误后原验证码仍可验证'

$temporaryTeacher = @{
    Name = $teacherRequest.Name; Username = "temp.$tag"; Email = "temp.$tag@lessonrelay.example"
    Role = 'Teacher'; TeacherNumber = "TEMP-$tag"; Password = $password
}
$temporary = Request POST /api/people $admin $temporaryTeacher -Expected 201
$tempId = $temporary.account.userId
Verify-Account $temporaryTeacher $temporary.delivery
$temporaryToken = Header (Sign-In $temporaryTeacher)
$phoneDelivery = Request POST /api/me/phone/send $temporaryToken @{ Phone = $firstNumber }
$bound = Request POST /api/me/phone/verify $temporaryToken @{ Code = $phoneDelivery.demoCode }
Assert-That ($bound.phoneVerifiedAt -and $bound.phone -eq "+86$firstNumber") '手机号验证或规范化失败'
Request POST /api/me/phone/verify $temporaryToken @{ Code = $phoneDelivery.demoCode } -Expected 400 | Out-Null
Request POST /api/me/phone/send $firstTeacherSession @{ Phone = $firstNumber } -Expected 409 | Out-Null

$updatedRequest = $teacherRequest.Clone()
$updatedRequest.Name = '修改后的教师名'
$updatedRequest.Email = "updated.$tag@lessonrelay.example"
$teacherEdit = Request PUT "/api/people/$teacherId" $admin $updatedRequest
Assert-That ($teacherEdit.account.name -eq $updatedRequest.Name -and
    $null -eq $teacherEdit.account.emailVerifiedAt -and $teacherEdit.delivery.target -eq $updatedRequest.Email) '更换邮箱需重新验证'
Request GET /api/me $firstTeacherSession -Expected 401
Sign-In $updatedRequest 403 | Out-Null
Verify-Account $updatedRequest $teacherEdit.delivery
$teacherToken = Header (Sign-In $updatedRequest)

Request POST "/api/people/$staffId/deactivate" $admin | Out-Null
Request POST /api/auth/email/send -Body @{ Username = $staffRequest.Username; Password = $staffRequest.Password } -Expected 403 | Out-Null
Request GET /api/students $academic -Expected 401
Sign-In $staffRequest 403 | Out-Null
Request POST "/api/people/$staffId/restore" $admin | Out-Null
Request GET /api/students $academic -Expected 401
$academic = Header (Sign-In $staffRequest)
Request GET /api/students $academic | Out-Null

$roleSwap = $temporaryTeacher.Clone()
$roleSwap.Role = 'Administrator'
$roleSwap.TeacherNumber = $null
$converted = Request PUT "/api/people/$tempId" $admin $roleSwap
Assert-That ($converted.account.role -eq 'Administrator' -and $null -eq $converted.account.teacherNumber) '无历史账号变更角色失败'
Request GET /api/me $temporaryToken -Expected 401
Request DELETE "/api/people/$tempId" $admin -Expected 204
Request GET "/api/people/$tempId" $admin -Expected 404 | Out-Null

$student = Request POST /api/students $academic @{ Name = '人员验收学员'; StudentNumber = "S-$tag" } -Expected 201
$day = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow, 'Asia/Shanghai').Date.AddDays(1).ToString('yyyy-MM-dd')
$subject = '阅读'
$updatedTeaching = Request PUT "/api/teachers/$teacherId" $academic @{ Subjects = @($subject); SchedulingNotes = '方案验收' }
Assert-That ($updatedTeaching.teacherNumber -eq $updatedRequest.TeacherNumber -and $updatedTeaching.subjects[0] -eq $subject) '教师账号和教学档案 ID 不一致'
foreach ($path in "/api/teachers/$teacherId/availability", "/api/students/$($student.id)/availability") {
    Request POST $path $academic @{ Date = $day; Start = '09:00:00'; End = '11:00:00' } -Expected 201 | Out-Null
}
$lesson = Request POST /api/lessons $academic @{
    StudentId = $student.id; TeacherId = $teacherId; Start = "${day}T09:00:00"; End = "${day}T10:00:00"
    Subject = $subject; Location = '教室 203'
} -Expected 201
$impacted = Request GET "/api/people/$teacherId/future-lessons" $admin
Assert-That ($impacted.Count -eq 1 -and $impacted[0].lessonId -eq $lesson.lessonId) '停用前未列出生效课节'
$stillActive = Request POST "/api/people/$teacherId/deactivate" $admin -Expected 409
Assert-That ($stillActive.title -match "#$($lesson.lessonId)") '停用冲突未给出具体的课节编号'
Request DELETE "/api/people/$teacherId" $admin -Expected 409 | Out-Null
Request DELETE "/api/people/$staffId" $admin -Expected 409 | Out-Null
Request POST "/api/lessons/$($lesson.lessonId)/cancel" $academic @{ ScheduleVersion = $lesson.scheduleVersion } -Expected 204
Request POST "/api/people/$teacherId/deactivate" $admin | Out-Null
Request GET /api/me $teacherToken -Expected 401
$historical = Request GET "/api/lessons/$($lesson.lessonId)" $academic
Assert-That ($historical.lesson.teacherId -eq $teacherId -and $historical.lesson.isCancelled) '停用账号后课节历史丢失'

Write-Host "人员管理和联系方式验证通过 $checks 项断言。"
