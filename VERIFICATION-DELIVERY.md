# 真实邮箱和短信验证码

## 邮箱验证

课有回响的 API 使用 SMTP 和 TLS 发送六位验证码。管理员新增人员或修改邮箱后，系统向该邮箱提交邮件。登录页选择「验证邮箱」，填写课有回响账号和密码，即可点击「发送验证码」。邮件发往管理员已登记的邮箱。也可以直接填写已收到的验证码，点击「完成验证」，然后用原密码登录。

在运行 API 的电脑配置以下环境变量。QQ 邮箱使用 SMTP 授权码。示例用 PowerShell 7.2 或更高版本，授权码通过掩码输入。

```powershell
$env:ContactVerification__EmailMode = 'Smtp'
$env:ContactVerification__ShowDemoCode = 'false'
$env:ContactVerification__Smtp__Host = 'smtp.qq.com'
$env:ContactVerification__Smtp__Port = '587'
$env:ContactVerification__Smtp__Tls = 'StartTls'
$env:ContactVerification__Smtp__Username = Read-Host '发件邮箱'
$env:ContactVerification__Smtp__From = $env:ContactVerification__Smtp__Username
$env:ContactVerification__Smtp__Password = Read-Host -MaskInput 'SMTP 授权码'
```

若邮箱服务商要求从连接开始就加密，使用服务商提供的端口并把 `Tls` 设为 `SslOnConnect`，常用端口为 465。两个模式都要求证书通过验证。服务端返回提交成功时表示发件服务器接受邮件。用户可检查收件箱或垃圾邮件。 [MailKit TLS 配置](https://mimekit.net/docs/html/T_MailKit_Security_SecureSocketOptions.htm)

## 阿里云号码认证短信

在「号码认证服务 → 短信认证」开通服务。查看控制台中的可用签名和模板。下面使用 `速通互联验证码` 和 `100001`，模板变量为 `code` 和 `min`。如控制台的签名或模板编号不同，请替换为同样使用这两个变量的配置。调用的是号码认证服务的 `SendSmsVerifyCode`。API 生成并校验验证码，阿里云负责发送。 [个人开发者接入说明](https://help.aliyun.com/zh/pnvs/use-cases/sms-verify-for-individual-developers) · [SendSmsVerifyCode 接口](https://help.aliyun.com/zh/pnvs/developer-reference/api-dypnsapi-2017-05-25-sendsmsverifycode)

单机发布包可在解压目录打开 Windows 自带的 PowerShell，运行 `powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\Configure-AliyunSms.ps1`。运行策略只作用于这次启动的 PowerShell。向导将签名和模板合并到 `api\appsettings.Local.json`，并保留原数据库配置。密钥保存在运行 API 的 Windows 账户的用户变量中。已配置的凭据会保留。轮换时附加 `-ReplaceKey`，只检查配置时附加 `-Check`。配置后关闭旧客户端和 API，再双击 `Start-LessonRelay.cmd`。

如果 API 由独立服务启动，可在其运行环境中使用下列变量。该 RAM 用户只需 `dypns:SendSmsVerifyCode` 权限。

```powershell
$env:LessonRelay__SmsMode = 'Aliyun'
$env:ContactVerification__Aliyun__SignName = '速通互联验证码'
$env:ContactVerification__Aliyun__TemplateCode = '100001'
$env:ALIBABA_CLOUD_ACCESS_KEY_ID = Read-Host -MaskInput '阿里云 AccessKey ID'
$env:ALIBABA_CLOUD_ACCESS_KEY_SECRET = Read-Host -MaskInput '阿里云 AccessKey Secret'
```

默认使用控制台的「默认方案」。如需指定其他方案，设置 `ContactVerification__Aliyun__SchemeName`。在当前 PowerShell 启动新版 API，或从解压目录运行 `./Start-LessonRelay.cmd` 启动单机版。手机号绑定与短信登录都通过该渠道发送中国大陆手机号验证码。新版运行后，先用账号密码登录，在「个人中心」绑定手机号，再退出并选择「短信验证码登录」。API 返回发送成功表示阿里云已受理，送达以手机收到短信或控制台回执为准。

## 腾讯云短信

腾讯云短信需要开通应用并准备已审核的短信签名和模板。模板使用一个变量传入六位验证码，例如「您的验证码为{1}，5分钟内有效。」登录和绑定可用同一模板，也可分别配置。

```powershell
$env:LessonRelay__SmsMode = 'Tencent'
$env:ContactVerification__ShowDemoCode = 'false'
$env:ContactVerification__Tencent__SecretId = Read-Host -MaskInput '腾讯云 SecretId'
$env:ContactVerification__Tencent__SecretKey = Read-Host -MaskInput '腾讯云 SecretKey'
$env:ContactVerification__Tencent__AppId = Read-Host '短信 SDK AppID'
$env:ContactVerification__Tencent__SignName = Read-Host '已审核短信签名'
$env:ContactVerification__Tencent__TemplateId = Read-Host '已审核短信模板 ID'
$env:ContactVerification__Tencent__Region = 'ap-guangzhou'
```

如分别使用绑定和登录模板，可设置 `ContactVerification__Tencent__BindTemplateId` 和 `ContactVerification__Tencent__LoginTemplateId`。没有专用配置时使用 `TemplateId`。用通过邮箱验证的教师账号登录，在「个人中心」验证并绑定手机号。退出后可用登录页的「短信验证码登录」。腾讯云接口返回 `Ok` 表示平台受理，运营商送达通过平台回执或收件手机确认。 [腾讯云 SendSms](https://cloud.tencent.com/document/api/382/55981) · [腾讯云 TC3 签名](https://cloud.tencent.com/document/api/213/30654)

## 启动和失败处理

- 将配置留在 API 主机。用上面设置变量的同一个 PowerShell 进程启动新版。单机发布包可在解压目录运行 `./Start-LessonRelay.cmd`。若同一端口仍有旧版 API 在运行，先切换到新版服务。长期部署可由运行服务的账户从受保护的凭据存储注入这些变量。
- 发布包默认演示。上线时请显式设置真实通道并关闭 `ShowDemoCode`。如果暂时只有邮件，可将 `LessonRelay__SmsMode` 设为 `Disabled`，老师仍可用账号密码登录。邮箱渠道同样支持 `Disabled`。
- 发送失败时，已保存的人员账号仍处于待验证状态。失败的验证码作废。达到重发间隔后，可在登录页「验证邮箱」重发，管理员也可从人员详情重发。验证码有效期 5 分钟，60 秒后可重发，最多试错 5 次。邮件、手机绑定和短信登录分别核销。
- SMTP 授权码和云短信密钥只在服务器运行时使用。勿放入发布包、源码和聊天消息。已暴露的阿里云 AccessKey 请在 RAM 控制台轮换。 [阿里云泄露处理说明](https://help.aliyun.com/zh/ram/user-guide/solution-to-accesskey-leakage)

## 验证命令

```powershell
dotnet build LessonRelay.sln --no-restore
dotnet run --project scripts/verification-transport-smoke
pwsh -File scripts/Invoke-IsolatedVerification.ps1 -Suite People
pwsh -File scripts/Invoke-IsolatedVerification.ps1 -Suite V1
pwsh -File scripts/Invoke-IsolatedVerification.ps1 -Suite EmailFailure
```

经收件人授权的真实 SMTP 测试需设置上述 SMTP 变量，以及仅供测试使用的 `LESSON_RELAY_SMTP_TEST_RECIPIENT`，然后运行 `Invoke-IsolatedVerification.ps1 -Suite EmailLive`。隔离测试会创建并清理临时数据库，并提交一封真实验证码邮件。
