#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $ApiUrl = 'http://127.0.0.1:5197',
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/v10-verification'),
    [switch] $PrepareOnly,
    [switch] $DeferAvatarReset,
    [switch] $AfterRestart
)
$ErrorActionPreference = 'Stop'
$ApiUrl = $ApiUrl.TrimEnd('/')
$checks = 0
$demoPassword = 'RelayIELTS!10'
$phone = '+12025550123'
$teacherLogin = 'ielts-teacher'
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

function Assert-That([bool] $Condition, [string] $Message) {
    if (!$Condition) { throw $Message }
    $script:checks++
}
function Request {
    param([string] $Method, [string] $Path, [hashtable] $Headers = @{}, $Body = $null, [int] $Expected = 200, $Form = $null)
    $params = @{ Uri = "$ApiUrl$Path"; Method = $Method; Headers = $Headers; SkipHttpErrorCheck = $true; TimeoutSec = 30 }
    if ($null -ne $Body) {
        $params.ContentType = 'application/json; charset=utf-8'
        $params.Body = ConvertTo-Json -InputObject $Body -Depth 12 -Compress
    }
    if ($Form) { $params.Form = $Form }
    $response = Invoke-WebRequest @params
    if ($response.StatusCode -ne $Expected) {
        $content = $response.Content
        if ($content -is [byte[]]) { $content = [Text.Encoding]::UTF8.GetString($content) }
        throw "$Method $Path returned $($response.StatusCode) expected $Expected. $content"
    }
    $script:checks++
    if ($response.Content -and $response.Headers.'Content-Type' -match 'json') {
        $json = if ($response.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($response.Content) } else { $response.Content }
        ConvertFrom-Json -InputObject $json -NoEnumerate
    }
}
function Header($Account) { @{ Authorization = "Bearer $($Account.accessToken)" } }
function Login($User, $Password = $demoPassword) {
    Request POST /api/auth/login -Body @{ Username = $User; Password = $Password }
}
function AddAccount($Username, $Name, $Role, $Number) {
    $input = @{ Username = $Username; Password = $demoPassword; Email = "$Username@lessonrelay.example"; Name = $Name; Role = $Role }
    if ($Number) { $input.TeacherNumber = $Number }
    $record = Request POST /api/people $admin $input -Expected 201
    Request POST /api/auth/verify-email -Body @{
        Username = $Username; Password = $demoPassword; Code = $record.delivery.demoCode
    } -Expected 204
    Login $Username
}
function Binary($path, $headers, $destination) {
    Invoke-WebRequest "$ApiUrl$path" -Headers $headers -OutFile $destination
    Assert-That ((Get-Item -LiteralPath $destination).Length -gt 0) "空文件 $path"
}
function SameFile($one, $two) { (Get-FileHash -LiteralPath $one).Hash -eq (Get-FileHash -LiteralPath $two).Hash }
function Day($value) { $value.ToString('yyyy-MM-dd') }
function At($day, $hour) { "$(Day $day)T${hour}:00" }
function Availability($path, $day, $start, $end) {
    Request POST "$path/availability" $staff @{ Date = (Day $day); Start = "${start}:00"; End = "${end}:00" } -Expected 201 | Out-Null
}
function NewLesson($student, $teacher, $day, $start, $end, $token = $staff) {
    Request POST /api/lessons $token @{
        StudentId = $student; TeacherId = $teacher; Subject = '雅思阅读'; Location = 'V1.0 演示教室'
        Start = (At $day $start); End = (At $day $end)
    } -Expected 201
}
function CheckWorkbook($file, $lessonId, [bool] $pending) {
    $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $file).Path)
    try {
        function ReadEntry($path) {
            $reader = [IO.StreamReader]::new($zip.GetEntry($path).Open())
            try { $reader.ReadToEnd() } finally { $reader.Dispose() }
        }
        $book = [xml](ReadEntry 'xl/workbook.xml')
        Assert-That (($book.workbook.sheets.sheet.name -join '|') -eq '授课汇总|课节明细|请假与改期明细') '工作簿三张表不匹配'
        $sheet = [xml](ReadEntry 'xl/worksheets/sheet2.xml')
        $manager = [Xml.XmlNamespaceManager]::new($sheet.NameTable)
        $manager.AddNamespace('x', $sheet.DocumentElement.NamespaceURI)
        $rows = $sheet.SelectNodes('//x:sheetData/x:row[@r>1]', $manager)
        Assert-That ($rows.Count -eq 1) '导出表行数与页面筛选结果不一致'
        $row = $rows[0]
        $cellId = $row.SelectSingleNode("x:c[@r='A2']/x:v", $manager)
        $start = $row.SelectSingleNode("x:c[@r='F2']/x:v", $manager)
        $minutes = $row.SelectSingleNode("x:c[@r='J2']/x:v", $manager)
        Assert-That ($cellId.InnerText -eq "$lessonId" -and $start.InnerText -match '^[0-9]+(\.[0-9]+)?$') '课节编号或计划日期未按数值导出'
        if ($pending) {
            $shared = ReadEntry 'xl/sharedStrings.xml'
            Assert-That (!$minutes -and $shared -match '待核对') '待核对行不应有实际课时'
        } else {
            $actual = $row.SelectSingleNode("x:c[@r='I2']/x:v", $manager)
            Assert-That ($actual.InnerText -match '^[0-9]+$' -and $minutes.InnerText -eq '90') '实际日期和分钟数应为数值'
        }
    } finally { $zip.Dispose() }
}
function BuildPdf($file) {
    $text = [Text.StringBuilder]::new("%PDF-1.4`n")
    $objects = @(
        '<< /Type /Catalog /Pages 2 0 R >>',
        '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> >>'
    )
    $offsets = foreach ($index in 0..2) {
        $pos = $text.Length
        [void]$text.Append("$($index+1) 0 obj`n$($objects[$index])`nendobj`n")
        $pos
    }
    $xref = $text.Length
    [void]$text.Append("xref`n0 4`n0000000000 65535 f `n")
    foreach ($offset in $offsets) { [void]$text.Append(("{0:D10} 00000 n `n" -f $offset)) }
    [void]$text.Append("trailer`n<< /Root 1 0 R /Size 4 >>`nstartxref`n$xref`n%%EOF`n")
    [IO.File]::WriteAllText($file, $text.ToString(), [Text.Encoding]::ASCII)
}

$replacement = Join-Path $OutputDirectory 'avatar-replacement.jpg'
if ($AfterRestart) {
    $teacher = Header (Login $teacherLogin)
    $persisted = Join-Path $OutputDirectory 'avatar-after-restart.jpg'
    Binary '/api/me/avatar' $teacher $persisted
    Assert-That (SameFile $replacement $persisted) '重启后头像没有保留'
    Request DELETE /api/me/avatar $teacher -Expected 204
    Request GET /api/me/avatar $teacher -Expected 204
    Write-Host "重启后头像持久化与恢复默认通过 $checks 项断言。"
    return
}

$admin = Header (Login sysadmin 'RelayAdmin!26')
$staff = Header (AddAccount 'ielts-staff' '林教务' 'Administrator' '')
$teacherAccount = AddAccount $teacherLogin '周老师' 'Teacher' 'IELTS-T01'
$teacherId = $teacherAccount.userId
$passwordSession = Header $teacherAccount
$otherAccount = AddAccount 'ielts-other' '陈老师' 'Teacher' 'IELTS-T02'
$other = Header $otherAccount
$otherId = $otherAccount.userId
Request PUT "/api/teachers/$teacherId" $staff @{ Subjects = @('雅思阅读'); SchedulingNotes = 'V1.0 合成' } | Out-Null
Request PUT "/api/teachers/$otherId" $staff @{ Subjects = @('雅思阅读'); SchedulingNotes = '权限对照' } | Out-Null
$first = Request POST /api/students $staff @{ Name = '周同学'; StudentNumber = 'IELTS-S01' } -Expected 201
$second = Request POST /api/students $staff @{ Name = '周同学'; StudentNumber = 'IELTS-S02' } -Expected 201
$block = Request POST /api/students $staff @{ Name = '排期冲突对照'; StudentNumber = 'IELTS-S03' } -Expected 201
$firstId = $first.id
$secondId = $second.id

Request POST /api/auth/sms/send -Body @{ Phone = $phone } -Expected 403 | Out-Null
$binding = Request POST /api/me/phone/send $passwordSession @{ Phone = $phone }
Request POST /api/me/phone/verify $passwordSession @{ Code = $binding.demoCode } | Out-Null
Request POST /api/auth/sms/login -Body @{ Phone = $phone; Code = $binding.demoCode } -Expected 400 | Out-Null

$today = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTimeOffset]::UtcNow, 'Asia/Shanghai').Date
$tomorrow = $today.AddDays(1)
$past = $today.AddDays(-1)
$monday = $today.AddDays(-(([int]$today.DayOfWeek + 6) % 7))
$sunday = $monday.AddDays(13)
if ($PrepareOnly) {
    Availability "/api/teachers/$teacherId" $past '08:00' '12:00'
    Availability "/api/students/$firstId" $past '08:00' '12:00'
    Availability "/api/teachers/$teacherId" $tomorrow '09:00' '12:00'
    Availability "/api/students/$firstId" $tomorrow '09:00' '12:00'
    Availability "/api/teachers/$teacherId" $sunday '12:00' '18:00'
    Availability "/api/students/$firstId" $sunday '12:00' '18:00'
    $lesson = NewLesson $firstId $teacherId $tomorrow '09:00' '10:00'
    $pending = NewLesson $firstId $teacherId $past '09:00' '10:00'
    Write-Host "教务 ielts-staff，教师 $teacherLogin，演示密码 $demoPassword，合成手机号 $phone。"
    Write-Host "改期课节 $($lesson.lessonId)；待核对课节 $($pending.lessonId)。"
    return
}

$sm = Request POST /api/auth/sms/send -Body @{ Phone = $phone }
Assert-That ($sm.demoCode -match '^\d{6}$' -and ([datetime]$sm.expiresAt - [datetime]$sm.sentAt).TotalMinutes -eq 5 -and
    ([datetime]$sm.resendAt - [datetime]$sm.sentAt).TotalSeconds -eq 60) '验证码策略与演示状态不匹配'
Request POST /api/auth/sms/send -Body @{ Phone = $phone } -Expected 429 | Out-Null
$wrong = if ($sm.demoCode -eq '000000') { '000001' } else { '000000' }
Request POST /api/auth/sms/login -Body @{ Phone = $phone; Code = $wrong } -Expected 400 | Out-Null
$logged = Request POST /api/auth/sms/login -Body @{ Phone = $phone; Code = $sm.demoCode }
$teacher = Header $logged
Assert-That ($logged.userId -eq $teacherId -and $logged.role -eq 'Teacher') '短信登录未复用原会话角色'
Request POST /api/auth/sms/login -Body @{ Phone = $phone; Code = $sm.demoCode } -Expected 400 | Out-Null

# This clock fixture is only enabled by the isolated MySQL runner.
$testPort = 0
if ([int]::TryParse($env:LessonRelayTestMySqlPort, [ref]$testPort) -and $testPort -ge 33500 -and
    ([uri]$ApiUrl).Host -eq '127.0.0.1') {
    function AgeSms([int] $seconds) {
        & mysql --no-defaults --protocol=tcp -h 127.0.0.1 -P "$testPort" -u root lesson_relay_verify -e "UPDATE ContactChallenges SET SentAt=DATE_SUB(SentAt,INTERVAL $seconds SECOND) WHERE AccountId=$teacherId AND Kind=2"
        if ($LASTEXITCODE) { throw 'Could not advance the isolated SMS fixture.' }
    }
    AgeSms 61
    $expiring = Request POST /api/auth/sms/send -Body @{ Phone = $phone }
    Assert-That ($expiring.demoCode -ne $sm.demoCode) '重发生成了与旧验证码相同的验证码'
    Request POST /api/auth/sms/login -Body @{ Phone = $phone; Code = $sm.demoCode } -Expected 400 | Out-Null
    AgeSms 301
    $expired = Request POST /api/auth/sms/login -Body @{ Phone = $phone; Code = $expiring.demoCode } -Expected 400
    Assert-That ($expired.title -match '5 分钟') '已过期短信码仍可登录'
    $limited = Request POST /api/auth/sms/send -Body @{ Phone = $phone }
    $wrong = if ($limited.demoCode -eq '000000') { '000001' } else { '000000' }
    1..5 | ForEach-Object { Request POST /api/auth/sms/login -Body @{ Phone = $phone; Code = $wrong } -Expected 400 | Out-Null }
    $locked = Request POST /api/auth/sms/login -Body @{ Phone = $phone; Code = $limited.demoCode } -Expected 400
    Assert-That ($locked.title -match '5 次') '多次错误后验证码仍可登录'
    AgeSms 61
    $toRevoke = Request POST /api/auth/sms/send -Body @{ Phone = $phone }
    Request POST "/api/people/$teacherId/deactivate" $admin | Out-Null
    Request POST /api/auth/sms/send -Body @{ Phone = $phone } -Expected 403 | Out-Null
    Request POST /api/auth/sms/login -Body @{ Phone = $phone; Code = $toRevoke.demoCode } -Expected 403 | Out-Null
    Request GET /api/me $teacher -Expected 401 | Out-Null
    Request POST "/api/people/$teacherId/restore" $admin | Out-Null
    Request POST /api/auth/sms/login -Body @{ Phone = $phone; Code = $toRevoke.demoCode } -Expected 400 | Out-Null
    AgeSms 61
    $fresh = Request POST /api/auth/sms/send -Body @{ Phone = $phone }
    $teacher = Header (Request POST /api/auth/sms/login -Body @{ Phone = $phone; Code = $fresh.demoCode })
}

Availability "/api/teachers/$teacherId" $tomorrow '08:00' '12:00'
Availability "/api/students/$firstId" $tomorrow '08:00' '12:00'
Availability "/api/teachers/$teacherId" $sunday '12:00' '17:00'
Availability "/api/students/$firstId" $sunday '13:00' '15:00'
Availability "/api/students/$($block.id)" $sunday '13:00' '15:00'
$lesson = NewLesson $firstId $teacherId $tomorrow '09:00' '10:00'
$lessonId = $lesson.lessonId
$suggestionBase = "/api/lessons/$lessonId/reschedule-suggestions"
$note = '周日下午可以，最好三点以后'
$maybe = Request POST "$suggestionBase/extract" $staff @{ Text = $note; AllowExternal = $false }
Assert-That (!$maybe.startDate -and $maybe.earliest -eq '12:00:00' -and $maybe.latest -eq '18:00:00' -and
    $maybe.preferredAfter -eq '15:00:00' -and $maybe.needsConfirmation.Count -gt 0 -and $maybe.evidence -contains '周日下午') '模糊日期或软偏好被误作硬限制'
$normal = Request POST "$suggestionBase/extract" $staff @{ Text = '下周日下午可以，最好三点以后'; AllowExternal = $false }
Assert-That ($normal.startDate -eq (Day $sunday) -and $normal.endDate -eq (Day $sunday)) '明确相对日期误提取'
Request POST "$suggestionBase/extract" $staff @{ Text = $note; AllowExternal = $true } -Expected 503 | Out-Null

# The user-confirmed date is copied into the reviewed request while the soft preference is preserved.
$slots = Request POST "$suggestionBase/candidates" $staff @{
    StartDate = (Day $sunday); EndDate = (Day $sunday); Earliest = $maybe.earliest; Latest = $maybe.latest; PreferredAfter = $maybe.preferredAfter
}
Assert-That ($slots.options.Count -ge 1 -and $slots.options.Count -le 3 -and
    @($slots.options | Where-Object { ([datetime]$_.start).Hour -lt 15 }).Count -gt 0 -and
    $null -eq $slots.options[0].teacherWaitDeltaMinutes -and $null -eq $slots.options[0].studentWaitDeltaMinutes) '硬时段、软偏好和等待数据不足的处理不正确'
$firstSlot = $slots.options[0]
$change = Request POST "/api/lessons/$lessonId/reschedules" $staff @{
    ScheduleVersion = 1; NewStart = ([datetime]$firstSlot.start).ToString('yyyy-MM-ddTHH:mm:ss')
    NewEnd = ([datetime]$firstSlot.end).ToString('yyyy-MM-ddTHH:mm:ss'); Reason = '教务核对日期后申请'
} -Expected 201
$occupied = NewLesson $block.id $teacherId $sunday (([datetime]$firstSlot.start).ToString('HH:mm')) (([datetime]$firstSlot.end).ToString('HH:mm'))
Request POST "/api/reschedules/$($change.id)/approve" $teacher -Expected 409 | Out-Null
$kept = Request GET "/api/lessons/$lessonId" $teacher
Assert-That ($kept.lesson.scheduleVersion -eq 1 -and $kept.reschedules[0].status -eq 'Pending') '审批冲突改变了原排期或申请状态'
Request POST "/api/lessons/$($occupied.lessonId)/cancel" $staff @{ ScheduleVersion = 1 } -Expected 204
Request POST "/api/reschedules/$($change.id)/approve" $teacher -Expected 204
$approved = Request GET "/api/lessons/$lessonId" $teacher
Assert-That ($approved.lesson.scheduleVersion -eq 2 -and $approved.reschedules[0].status -eq 'Approved' -and $approved.lesson.isConfirmed) '复用审批、确认或历史失败'

Availability "/api/teachers/$teacherId" $past '08:00' '12:00'
Availability "/api/teachers/$otherId" $past '08:00' '12:00'
Availability "/api/students/$firstId" $past '08:00' '12:00'
Availability "/api/students/$secondId" $past '08:00' '12:00'
$reconcile = NewLesson $firstId $teacherId $past '08:00' '09:30'
$foreign = NewLesson $secondId $otherId $past '09:00' '10:30'
$lessonId = $reconcile.lessonId
$week = Day $past
$both = Request GET "/api/lessons?weekStart=$week&search=$([uri]::EscapeDataString('周同'))&subject=$([uri]::EscapeDataString('阅读'))&status=AwaitingConfirmation" $staff
Assert-That (@($both.studentNumber | Sort-Object -Unique).Count -eq 2) '同名学生的编号未区分'
$mine = Request GET "/api/lessons?weekStart=$week&search=$([uri]::EscapeDataString('周同'))" $teacher
Assert-That ($mine.Count -eq 1 -and $mine[0].lessonId -eq $lessonId) '老师模糊搜索跨越本人范围'
$teacherSearch = Request GET "/api/lessons?weekStart=$week&search=IELTS-T02" $staff
Assert-That ($teacherSearch.Count -eq 1 -and $teacherSearch[0].lessonId -eq $foreign.lessonId) '按教师编号搜索失败'
$teacherNameSearch = Request GET "/api/lessons?weekStart=$week&search=$([uri]::EscapeDataString('陈老'))" $staff
Assert-That ($teacherNameSearch.Count -eq 1 -and $teacherNameSearch[0].lessonId -eq $foreign.lessonId) '按教师姓名模糊搜索失败'

$month = $past.ToString('yyyy-MM')
$studentSearch = [uri]::EscapeDataString('周同')
$pending = Request GET "/api/monthly-reports?month=$month&studentSearch=$studentSearch&needsCheck=true" $teacher
Assert-That ($pending.lessons.Count -eq 1 -and $pending.lessons[0].needsReconciliation -and
    $pending.summary[0].heldCount -eq 0) '待核对课节不应计入实际授课'
$pendingExcel = Join-Path $OutputDirectory 'V1.0待核对月报.xlsx'
Binary "/api/monthly-reports/export?month=$month&studentSearch=$studentSearch&needsCheck=true" $teacher $pendingExcel
CheckWorkbook $pendingExcel $lessonId $true
Request GET "/api/monthly-reports?month=$month&teacherId=$otherId" $teacher -Expected 403 | Out-Null
Request GET "/api/monthly-reports/export?month=$month&teacherId=$otherId" $teacher -Expected 403 | Out-Null
$crossScope = Request GET "/api/monthly-reports?month=$month&lessonId=$($foreign.lessonId)" $teacher
Assert-That ($crossScope.lessons.Count -eq 0) '通过编号过滤泄露了另一位老师的课节'

Request POST "/api/lessons/$lessonId/attendance" $teacher @{
    ScheduleVersion = 1; ActualDate = (Day $past); Minutes = 90; Result = 'Held'
} -Expected 204
$cleared = Request GET "/api/monthly-reports?month=$month&needsCheck=true" $teacher
Assert-That ($cleared.lessons.Count -eq 0) '补登后未移出待核对列表'
$actual = Request GET "/api/monthly-reports?month=$month&lessonId=$lessonId&studentSearch=$studentSearch" $teacher
Assert-That ($actual.summary[0].heldCount -eq 1 -and $actual.summary[0].heldMinutes -eq 90 -and $actual.lessons[0].lessonId -eq $lessonId) '筛选后补登的实际节数或分钟不正确'

$notes = '课堂内容：定位关键词；学生表现：能找到证据句；课后作业：重做第三篇；下次重点：练习同义替换'
$feedbackBase = "/api/lessons/$lessonId/feedback"
$ai = Request POST "$feedbackBase/suggest" $teacher @{ Text = $notes; AllowExternal = $false }
Assert-That ($ai.nextFocus -match '同义替换') '原 AI 反馈建议未保留'
Request POST $feedbackBase $teacher @{
    Content = "## 阅读定位`n- 关键词`n- **证据句**"; Performance = $ai.performance; Homework = $ai.homework; NextFocus = $ai.nextFocus
} -Expected 201 | Out-Null

Add-Type -AssemblyName System.Drawing.Common
$avatar = Join-Path $OutputDirectory 'avatar-original.png'
$invalid = Join-Path $OutputDirectory 'avatar-invalid.png'
$corrupt = Join-Path $OutputDirectory 'avatar-corrupt.png'
$pdf = Join-Path $OutputDirectory '雅思阅读讲义.pdf'
$j = [Drawing.Bitmap]::new(12,12)
try {
    $j.SetPixel(2,2,[Drawing.Color]::Tomato)
    $j.Save($avatar,[Drawing.Imaging.ImageFormat]::Png)
    $j.SetPixel(3,3,[Drawing.Color]::SteelBlue)
    $j.Save($replacement,[Drawing.Imaging.ImageFormat]::Jpeg)
} finally { $j.Dispose() }
[IO.File]::WriteAllText($invalid, 'plain text, not a PNG')
[IO.File]::WriteAllBytes($corrupt, [byte[]]([IO.File]::ReadAllBytes($avatar)[0..32]))
BuildPdf $pdf
Request GET /api/me/avatar $teacher -Expected 204
Request PUT /api/me/avatar $teacher -Form @{ file = (Get-Item -LiteralPath $avatar) } | Out-Null
Request PUT /api/me/avatar $teacher -Form @{ file = (Get-Item -LiteralPath $invalid) } -Expected 400 | Out-Null
$badImage = Request PUT /api/me/avatar $teacher -Form @{ file = (Get-Item -LiteralPath $corrupt) } -Expected 400
Assert-That ($badImage.title -match '解码') '具有有效头部的损坏图片未经过实际解码校验'
$afterFailure = Join-Path $OutputDirectory 'avatar-retained.png'
Binary /api/me/avatar $teacher $afterFailure
Assert-That (SameFile $avatar $afterFailure) '头像更换失败覆盖了旧头像'
Request PUT /api/me/avatar $teacher -Form @{ file = (Get-Item -LiteralPath $replacement) } | Out-Null
Request GET /api/me/avatar $other -Expected 204
Request PUT "/api/people/$teacherId/avatar" $other -Form @{ file = (Get-Item -LiteralPath $avatar) } -Expected 404 | Out-Null

$attachments = "$feedbackBase/attachments"
$paper = Request POST $attachments $teacher -Form @{ file = (Get-Item -LiteralPath $pdf) } -Expected 201
$image = Request POST $attachments $teacher -Form @{ file = (Get-Item -LiteralPath $avatar) } -Expected 201
Request GET $attachments $staff -Expected 404 | Out-Null
Request GET "$attachments/$($paper.id)" $other -Expected 403 | Out-Null
Request DELETE "$attachments/$($image.id)" $other -Expected 403 | Out-Null
Request DELETE "$attachments/$($image.id)" $teacher -Expected 204
$withOne = Request GET $attachments $teacher
Assert-That ($withOne.Count -eq 1 -and $withOne[0].id -eq $paper.id) '草稿期移除附件失败'
Request POST "$feedbackBase/submit" $teacher -Expected 204
$download = Join-Path $OutputDirectory '附件下载对账.pdf'
Binary "$attachments/$($paper.id)" $staff $download
Assert-That (SameFile $pdf $download) '提交后教务下载的附件与原始内容不同'
Request DELETE "$attachments/$($paper.id)" $teacher -Expected 409 | Out-Null
$submitted = Request GET $feedbackBase $staff
Assert-That ($submitted.content -match '\*\*证据句\*\*') 'Markdown 保存改变了原文'
Request POST "$feedbackBase/deliver" $teacher | Out-Null
$actualExcel = Join-Path $OutputDirectory 'V1.0补登后月报.xlsx'
Binary "/api/monthly-reports/export?month=$month&lessonId=$lessonId&studentSearch=$studentSearch" $teacher $actualExcel
CheckWorkbook $actualExcel $lessonId $false

$template = Request POST /api/feedback-templates $teacher @{
    Title = '阶段阅读纠错模板'; Scenario = '限时训练后的复盘'; Subject = '雅思阅读'
    Content = '## 课堂内容'; Performance = '表现'; Homework = '阅读练习'; NextFocus = '同义替换'
} -Expected 201
$list = Request GET "/api/feedback-templates?search=$([uri]::EscapeDataString('训练后'))&subject=$([uri]::EscapeDataString('雅思阅读'))" $teacher
Assert-That ($list.Count -eq 1 -and $list[0].authorId -eq $teacherId) '模板标题、场景或科目筛选失败'
Request PUT "/api/feedback-templates/$($template.id)/favorite" $teacher -Expected 204
$favs = Request GET '/api/feedback-templates?favorites=true' $teacher
$otherFavs = Request GET '/api/feedback-templates?favorites=true' $other
Assert-That ($favs.Count -eq 1 -and $favs[0].isFavorite -and $otherFavs.Count -eq 0) '收藏范围不正确'
$authorImage = Join-Path $OutputDirectory 'template-author.jpg'
Binary "/api/feedback-templates/authors/$teacherId/avatar" $other $authorImage
Assert-That (SameFile $authorImage $replacement) '模板作者和个人中心头像不一致'
Request DELETE "/api/feedback-templates/$($template.id)/favorite" $teacher -Expected 204

if (!$DeferAvatarReset) {
    Request DELETE /api/me/avatar $teacher -Expected 204
    Request GET /api/me/avatar $teacher -Expected 204
}
$trace = [ordered]@{ Source = $note; Parsed = $maybe; ConfirmedDate = (Day $sunday); Options = $slots.options; LessonId = $approved.lesson.lessonId }
$trace | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $OutputDirectory '改期草稿核对.json') -Encoding utf8NoBOM
Write-Host "V1.0 通过 $checks 项断言。"
