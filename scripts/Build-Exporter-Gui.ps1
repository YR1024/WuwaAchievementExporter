#requires -Version 5.1

param(
    [switch]$RunFixtureTest,
    [switch]$CopyToArtifact,
    [string]$Output
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $root 'src\WuwaAchievementGui\WuwaAchievementGui.csproj'
if (-not $Output) { $output = Join-Path $root 'work\build\exporter-gui-3.8-release' }
$output = [IO.Path]::GetFullPath($output)
$runtimeTestRoot = Join-Path $root 'work\build\exporter-gui-3.8-runtime-test'
$managerTestRoot = Join-Path $root 'work\build\exporter-gui-3.8-manager-test'
$isolatedOutput = Join-Path $root 'work\build\exporter-gui-3.8-isolated'
$exe = Join-Path $output '鸣潮成就导出器.exe'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw '没有找到 dotnet，请安装 .NET 8 SDK 或更高版本 SDK。'
}

New-Item -ItemType Directory -Path $output -Force | Out-Null
& dotnet publish $project -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:ValidateExecutableReferencesMatchSelfContained=false `
    -p:DebugType=None -p:DebugSymbols=false `
    -o $output
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw 'GUI 单文件发布失败。'
}

$smokeStatus = Join-Path $output 'gui-smoke-status.txt'
$smoke = Start-Process -FilePath $exe -ArgumentList @(
    '--smoke-test',
    '--runtime-root', $runtimeTestRoot,
    '--manager-root', $managerTestRoot,
    '--status', $smokeStatus
) -PassThru -Wait -WindowStyle Hidden
if ($smoke.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $smokeStatus -PathType Leaf) -or
    (Get-Content -LiteralPath $smokeStatus -Raw).Trim() -ne 'gui_smoke_test=pass') {
    throw "GUI smoke-test 失败，退出码：$($smoke.ExitCode)"
}
Write-Host 'gui_smoke_test=pass' -ForegroundColor Green

New-Item -ItemType Directory -Path $isolatedOutput -Force | Out-Null
$isolatedExe = Join-Path $isolatedOutput '鸣潮成就导出器.exe'
$isolatedStatus = Join-Path $isolatedOutput 'isolated-smoke-status.txt'
Copy-Item -LiteralPath $exe -Destination $isolatedExe -Force
if (Test-Path -LiteralPath $isolatedStatus) { Remove-Item -LiteralPath $isolatedStatus -Force }
$isolatedSmoke = Start-Process -FilePath $isolatedExe -ArgumentList @(
    '--smoke-test',
    '--runtime-root', (Join-Path $isolatedOutput 'runtime-test'),
    '--manager-root', (Join-Path $isolatedOutput 'manager-test'),
    '--status', $isolatedStatus
) -PassThru -Wait -WindowStyle Hidden
if ($isolatedSmoke.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $isolatedStatus -PathType Leaf) -or
    (Get-Content -LiteralPath $isolatedStatus -Raw).Trim() -ne 'gui_smoke_test=pass') {
    throw "GUI 独立单 EXE smoke-test 失败，退出码：$($isolatedSmoke.ExitCode)"
}
Write-Host 'gui_single_exe_isolated=pass' -ForegroundColor Green
Write-Host ("gui_exe_size_bytes={0}" -f (Get-Item -LiteralPath $exe).Length) -ForegroundColor Green

if ($RunFixtureTest) {
    $fixtureProject = Join-Path $root 'src\WuwaAchievementFixture\WuwaAchievementFixture.csproj'
    $fixtureOutput = Join-Path $root 'work\build\exporter-gui-fixture'
    New-Item -ItemType Directory -Path $fixtureOutput -Force | Out-Null
    & dotnet publish $fixtureProject -c Release -r win-x64 --self-contained false -o $fixtureOutput
    if ($LASTEXITCODE -ne 0) { throw 'GUI 合成窗口样本构建失败。' }

    $fixture = Start-Process -FilePath (Join-Path $fixtureOutput 'WuwaAchievementFixture.exe') -ArgumentList '--3.8' `
        -PassThru -WindowStyle Hidden
    try {
        Start-Sleep -Seconds 2
        $fixtureJson = Join-Path $root 'work\build\exporter-gui-fixture-achievements.json'
        $fixtureStatus = Join-Path $root 'work\build\exporter-gui-fixture-status.txt'
        $test = Start-Process -FilePath $exe -ArgumentList @(
            '--fixture-test', $fixtureJson,
            '--runtime-root', $runtimeTestRoot,
            '--status', $fixtureStatus
        ) -PassThru -Wait -WindowStyle Hidden
        if ($test.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $fixtureJson -PathType Leaf)) {
            throw "GUI Fixture 捕获失败，退出码：$($test.ExitCode)"
        }
        $data = Get-Content -LiteralPath $fixtureJson -Raw | ConvertFrom-Json
        $groups = @($data.AchievementInfoResponse.achievement_group_info_list)
        $entries = @($groups | ForEach-Object { $_.achievement_entry_list })
        if ($groups.Count -ne 4 -or $entries.Count -ne 24) {
            throw "GUI Fixture 结果不符：groups=$($groups.Count), entries=$($entries.Count)"
        }
        if ([int]$data.AchievementInfoResponse.finished_achievement_num -ne 24 -or
            [int]$data.AchievementInfoResponse.achievement_finished_star -ne 160) { throw '3.8 汇总字段解析错误。' }
        Write-Host 'gui_fixture_e2e=pass (3.8 / 4 groups / 24 entries / stars=160 / finished=24)' -ForegroundColor Green
    }
    finally {
        if ($fixture -and -not $fixture.HasExited) { Stop-Process -Id $fixture.Id -Force }
    }
}

if ($CopyToArtifact) {
    $artifact = Join-Path $root 'artifacts\WuwaAchievementExporterGui-3.8-Candidate'
    New-Item -ItemType Directory -Path $artifact -Force | Out-Null
    Copy-Item -LiteralPath $exe -Destination (Join-Path $artifact '鸣潮成就导出器.exe') -Force
    Copy-Item -LiteralPath (Join-Path $root 'src\WuwaAchievementGui\README-使用说明.md') `
        -Destination (Join-Path $artifact 'README-使用说明.md') -Force
    Copy-Item -LiteralPath (Join-Path $root 'src\WuwaAchievementGui\THIRD-PARTY-NOTICES.txt') `
        -Destination (Join-Path $artifact 'THIRD-PARTY-NOTICES.txt') -Force
    Write-Host "已更新 GUI 成品：$artifact" -ForegroundColor Yellow
}

Write-Host "exporter_gui_build=$output" -ForegroundColor Green
