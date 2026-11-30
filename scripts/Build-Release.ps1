#requires -Version 7.0
[CmdletBinding()]
param([string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts'))

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$out = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
$stagingName = 'release-' + [Guid]::NewGuid().ToString('N')
$staging = (New-Item -ItemType Directory -Path (Join-Path $out $stagingName)).FullName
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $repo 'Directory.Build.props'))).Project.PropertyGroup.Version
$packageName = "LessonRelay-v$version-win-x64"
$package = (New-Item -ItemType Directory -Path (Join-Path $staging $packageName)).FullName
try {
    foreach ($project in @{ Name = 'Api'; Directory = 'api' }, @{ Name = 'Wpf'; Directory = 'wpf' }) {
        $file = Join-Path $repo "src/LessonRelay.$($project.Name)/LessonRelay.$($project.Name).csproj"
        dotnet publish $file -c Release -r win-x64 --no-restore --self-contained false -m:1 -o (Join-Path $package $project.Directory)
        if ($LASTEXITCODE) { throw "Could not publish LessonRelay.$($project.Name)." }
    }

    foreach ($path in 'README.md', 'SOURCES.md', 'THIRD-PARTY-NOTICES.txt', 'VERIFICATION-V1.md', 'VERIFICATION-V11.md', 'VERIFICATION-V12.md', 'VERIFICATION-DELIVERY.md', 'AI-DEVELOPMENT.md', 'scripts/Start-LessonRelay.cmd', 'scripts/Configure-AliyunSms.ps1') {
        Copy-Item -LiteralPath (Join-Path $repo $path) -Destination $package
    }
    foreach ($sampleVersion in 'v0.2', 'v0.3', 'v1.0') {
        $publishedSamples = New-Item -ItemType Directory -Path (Join-Path $package "samples/$sampleVersion") -Force
        Get-ChildItem -LiteralPath (Join-Path $repo "samples/$sampleVersion") -File |
            Copy-Item -Destination $publishedSamples.FullName
    }
    $releaseScripts = New-Item -ItemType Directory -Path (Join-Path $package 'scripts') -Force
    Copy-Item -LiteralPath (Join-Path $repo 'scripts/Verify-V03.ps1') -Destination $releaseScripts.FullName
    Copy-Item -LiteralPath (Join-Path $repo 'scripts/Verify-V10.ps1') -Destination $releaseScripts.FullName

    $assets = Get-Content -Raw -LiteralPath (Join-Path $repo 'src/LessonRelay.Api/obj/project.assets.json') | ConvertFrom-Json -AsHashtable
    foreach ($entry in $assets.libraries.GetEnumerator()) {
        if ($entry.Value.type -ne 'package') { continue }
        $packagePath = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $entry.Value.path } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (!$packagePath) { continue }
        $notices = @(Get-ChildItem -LiteralPath $packagePath -File | Where-Object Name -match '^(LICENSE|NOTICE|THIRD.PARTY)')
        if ($notices.Count -eq 0) { continue }
        $noticeDirectory = Join-Path $package ('licenses/' + $entry.Key.Replace('/', '-'))
        New-Item -ItemType Directory -Force -Path $noticeDirectory | Out-Null
        $notices | Copy-Item -Destination $noticeDirectory
    }

    $archive = Join-Path $out "$packageName.zip"
    Compress-Archive -LiteralPath $package -DestinationPath $archive -Force
    $sha = Get-FileHash -Algorithm SHA256 -LiteralPath $archive
    "{0}  {1}" -f $sha.Hash.ToLowerInvariant(), (Split-Path $archive -Leaf) |
        Set-Content -LiteralPath (Join-Path $out "$packageName.sha256") -Encoding ascii
    Write-Host $archive
} finally {
    $resolved = (Resolve-Path -LiteralPath $staging).Path
    if ((Split-Path $resolved -Parent) -eq $out -and (Split-Path $resolved -Leaf) -eq $stagingName) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
