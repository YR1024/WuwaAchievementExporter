$ErrorActionPreference = 'Stop'

function Find-VcTool([string]$Name) {
    $fromPath = Get-Command $Name -ErrorAction SilentlyContinue
    if ($fromPath) { return $fromPath.Source }

    $roots = @()
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
        $installation = & $vswhere -latest -products * -property installationPath
        if ($installation) { $roots += $installation }
    }
    $roots += Get-ChildItem 'C:\Program Files\Microsoft Visual Studio\*\*' -Directory -ErrorAction SilentlyContinue |
        ForEach-Object FullName

    foreach ($root in $roots | Select-Object -Unique) {
        $toolsets = Get-ChildItem (Join-Path $root 'VC\Tools\MSVC') -Directory -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending
        foreach ($toolset in $toolsets) {
            $candidate = Join-Path $toolset.FullName "bin\Hostx64\x64\$Name"
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
        }
    }
    throw "没有找到 $Name。请安装 Visual Studio 的 Desktop development with C++ 工作负载。"
}

$cl = Find-VcTool 'cl.exe'
$link = Join-Path (Split-Path -Parent $cl) 'link.exe'
if (-not (Test-Path -LiteralPath $link -PathType Leaf)) { $link = Find-VcTool 'link.exe' }
$source = Join-Path $PSScriptRoot 'bridge_stack_capture.cpp'
$output = Join-Path $PSScriptRoot 'bin\Release\win-x64'
$object = Join-Path $output 'bridge-stack-capture.obj'
$dll = Join-Path $output 'WuwaAchievementStackCapture.dll'

New-Item -ItemType Directory -Path $output -Force | Out-Null
& $cl /nologo /c /O2 /Oi /GS- /GR- /EHs-c- /Zl /utf-8 "/Fo$object" $source
if ($LASTEXITCODE -ne 0) { throw "cl.exe failed with exit code $LASTEXITCODE" }

& $link /nologo /dll /nodefaultlib /machine:x64 /entry:DllMainCRTStartup "/out:$dll" $object
if ($LASTEXITCODE -ne 0) { throw "link.exe failed with exit code $LASTEXITCODE" }

Write-Host $dll
