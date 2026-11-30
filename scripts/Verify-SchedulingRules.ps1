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

function Assert-That([bool] $Condition, [string] $Message) {
    if (!$Condition) { throw $Message }
    $script:checks++
}

function Request {
    param([string] $Method, [string] $Path, [hashtable] $Headers = @{}, $Body = $null, [int] $Expected = 200)
    $options = @{ Uri = "$ApiUrl$Path"; Method = $Method; Headers = $Headers; SkipHttpErrorCheck = $true; TimeoutSec = 30 }
    if ($null -ne $Body) {
        $options.ContentType = 'application/json; charset=utf-8'
        $options.Body = ConvertTo-Json -InputObject $Body -Depth 10 -Compress
    }
    $response = Invoke-WebRequest @options
    $content = $response.Content
    if ($content -is [byte[]]) { $content = [Text.Encoding]::UTF8.GetString($content) }
    Assert-That ($response.StatusCode -eq $Expected) "$Method $Path returned $($response.StatusCode): $content"
    if ($content -and $response.Headers.'Content-Type' -match 'json') {
        ConvertFrom-Json -InputObject $content -NoEnumerate
    }
}

function Token($Person) { @{ Authorization = "Bearer $($Person.accessToken)" } }
function SignIn($Name, $Password) { Request POST /api/auth/login -Body @{ Username = $Name; Password = $Password } }
function Day($Date) { $Date.ToString('yyyy-MM-dd') }
function At($Date, $Time) { "$(Day $Date)T${Time}:00" }
function Window($Path, $Date, $Start, $End) {
    Request POST "$Path/availability" $staff @{ Date = (Day $Date); Start = "${Start}:00"; End = "${End}:00" } -Expected 201 | Out-Null
}
function CreateLesson($Student, $Teacher, $Date, $Start, $End) {
    Request POST /api/lessons $staff @{ StudentId = $Student; TeacherId = $Teacher; Subject = '阅读'
        Location = '课项规则验收教室'; Start = (At $Date $Start); End = (At $Date $End) } -Expected 201
}
function MakeAccount($Name, $Label, $Role, $Number) {
    $payload = @{ Name = $Label; Username = $Name; Email = "$Name@lessonrelay.example"; Role = $Role; Password = 'RelayRules!26' }
    if ($Number) { $payload.TeacherNumber = $Number }
    $created = Request POST /api/people $admin $payload -Expected 201
    Request POST /api/auth/verify-email -Body @{ Username = $Name; Password = $payload.Password; Code = $created.delivery.demoCode } -Expected 204
    SignIn $Name $payload.Password
}
function Need($Student, $Start, $End, $Quantity, $Minutes) {
    @{ StudentId = $Student; Subject = '阅读'; StartDate = (Day $Start); EndDate = (Day $End); LessonsPerWeek = $Quantity
        Minutes = $Minutes; TeacherId = $t1; Location = '课项规则验收教室' }
}

$stamp = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$admin = Token (SignIn $AdminUsername $AdminPassword)
$staff = Token (MakeAccount "rules-$stamp-staff" '课项规则教务' 'Administrator' '')
$teacher = MakeAccount "rules-$stamp-t1" '建议课主讲教师' 'Teacher' "RULE-$stamp-T1"
$t1 = $teacher.userId
$t2 = (MakeAccount "rules-$stamp-t2" '建议课对照教师' 'Teacher' "RULE-$stamp-T2").userId
foreach ($id in @($t1, $t2)) { Request PUT "/api/teachers/$id" $staff @{ Subjects = @('阅读') } | Out-Null }
$s1 = (Request POST /api/students $staff @{ StudentNumber = "RULE-$stamp-S1"; Name = '课项规则学生' } -Expected 201).id
$s2 = (Request POST /api/students $staff @{ StudentNumber = "RULE-$stamp-S2"; Name = '占用对照学生' } -Expected 201).id
$today = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow, 'Asia/Shanghai').Date
$monday = $today.AddDays(7 - (([int] $today.DayOfWeek + 6) % 7))
$tuesday = $monday.AddDays(1)

Window "/api/teachers/$t1" $monday '09:00' '13:00'
Window "/api/teachers/$t2" $monday '09:00' '09:30'
Window "/api/students/$s1" $monday '09:00' '09:30'
Window "/api/students/$s1" $monday '10:00' '11:30'
Window "/api/students/$s2" $monday '11:30' '12:30'
$source = CreateLesson $s1 $t1 $monday '10:00' '11:00'
CreateLesson $s2 $t1 $monday '11:30' '12:30' | Out-Null
CreateLesson $s1 $t2 $monday '09:00' '09:30' | Out-Null
$path = "/api/lessons/$($source.lessonId)/reschedule-suggestions?startDate=$(Day $monday)&endDate=$(Day $monday)"
Request GET $path (Token $teacher) -Expected 403 | Out-Null
$suggestions = Request GET $path $staff
Assert-That ($suggestions.Count -eq 2) '只应推荐移除旧安排后剩余的两个 15 分钟起点'
$byTime = @($suggestions | Sort-Object start)
Assert-That (([DateTime] $byTime[0].start).ToString('HH:mm') -eq '10:15' -and
    ([DateTime] $byTime[1].end).ToString('HH:mm') -eq '11:30') '改期必须排除本课自身并允许相邻课节'
Assert-That ($byTime[0].teacherWaitDeltaMinutes -eq -15 -and $byTime[0].studentWaitDeltaMinutes -eq 15 -and
    $byTime[1].teacherWaitDeltaMinutes -eq -30 -and $byTime[1].studentWaitDeltaMinutes -eq 30) '师生等待差值错误'

$shape = Need $s1 $monday.AddDays(3) $monday.AddDays(8) 2 60
$request = Request POST /api/scheduling-requests $staff $shape -Expected 201
$requestPath = "/api/scheduling-requests/$($request.id)"
$initialIds = @($request.items.id)
Assert-That ($initialIds.Count -eq 4 -and
    $request.items[0].weekStart -eq (Day $monday) -and
    $request.items[0].startDate -eq (Day $monday.AddDays(3)) -and
    $request.items[-1].endDate -eq (Day $monday.AddDays(8))) '部分周课项展开错误'
$shape.StartDate = Day $monday.AddDays(2)
$shape.Minutes = 75
$request = Request PUT $requestPath $staff @{ Version = $request.version; Input = $shape }
Assert-That ($request.version -eq 2 -and ($request.items.id -join ',') -eq ($initialIds -join ',') -and $request.minutes -eq 75) '同周同序号应保留课项编号'
Request PUT $requestPath $staff @{ Version = 1; Input = $shape } -Expected 409 | Out-Null
$shape.LessonsPerWeek = 1
$request = Request PUT $requestPath $staff @{ Version = $request.version; Input = $shape }
Assert-That (($request.items.id -join ',') -eq (@($initialIds[0], $initialIds[2]) -join ',')) '缩减每周节数后保留编号错误'
$shape.LessonsPerWeek = 2
$request = Request PUT $requestPath $staff @{ Version = $request.version; Input = $shape }
Assert-That ($request.items.Count -eq 4 -and $request.items[0].id -eq $initialIds[0] -and
    $request.items[1].id -ne $initialIds[1]) '恢复数量不应复用已退休课项'
Request DELETE $requestPath $staff -Expected 204
Request GET $requestPath $staff -Expected 404 | Out-Null

Window "/api/teachers/$t1" $tuesday '14:00' '15:00'
Window "/api/students/$s1" $tuesday '14:00' '15:00'
$partial = Need $s1 $tuesday $tuesday.AddDays(7) 1 60
$demand = Request POST /api/scheduling-requests $staff $partial -Expected 201
$demandPath = "/api/scheduling-requests/$($demand.id)"
$plan = Request POST /api/schedule-drafts $staff @{ RequestIds = @($demand.id); Algorithm = 'Baseline'; Title = '课项记录保留验证' } -Expected 201
$planPath = "/api/schedule-drafts/$($plan.id)"
Assert-That ($plan.metrics.scheduled -eq 1 -and $plan.items.Count -eq 2) '未排课项应在草案中保留'
Request DELETE $demandPath $staff -Expected 409 | Out-Null
$partial.Notes = '修改后需重新求解'
$changed = Request PUT $demandPath $staff @{ Version = $demand.version; Input = $partial }
Request POST "$planPath/publish" $staff @{ Version = $plan.version } -Expected 409 | Out-Null
$plan = Request POST "$planPath/solve" $staff @{ Version = $plan.version; Algorithm = 'OrTools' }
$plan = Request POST "$planPath/publish" $staff @{ Version = $plan.version }
$published = Request GET $demandPath $staff
Assert-That ($published.items.Count -eq 2 -and $published.publishedItems -eq 1 -and
    $published.items[0].id -eq $changed.items[0].id -and $published.items[0].publishedLessonId) '部分发布应只登记对应课项'
Request DELETE $demandPath $staff -Expected 409 | Out-Null
Request POST "$demandPath/archive" $staff -Expected 204
$archived = Request GET $demandPath $staff
Assert-That ($archived.isArchived -and $archived.version -eq ($published.version + 1) -and
    $archived.items[0].publishedLessonId -eq $published.items[0].publishedLessonId) '归档应保留正式课节关联'
Request PUT $demandPath $staff @{ Version = $archived.version; Input = $partial } -Expected 409 | Out-Null
Request POST /api/schedule-drafts $staff @{ RequestIds = @($demand.id); Algorithm = 'Baseline'; Title = '拒绝已归档需求' } -Expected 409 | Out-Null

Write-Host "V0.3 课项规则和单节推荐通过 $checks 项断言。"
