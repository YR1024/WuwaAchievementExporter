$ErrorActionPreference = 'Stop'

$vcRoot = 'C:\Program Files\Microsoft Visual Studio\18\Enterprise\VC\Tools\MSVC\14.50.35717\bin\Hostx64\x64'
$cl = Join-Path $vcRoot 'cl.exe'
$link = Join-Path $vcRoot 'link.exe'
$source = Join-Path $PSScriptRoot 'bridge_icall_diag.cpp'
$output = Join-Path $PSScriptRoot 'bin\Release\win-x64'
$object = Join-Path $output 'bridge-icall.obj'
$dll = Join-Path $output 'WuwaInternalCallDiag.dll'

New-Item -ItemType Directory -Path $output -Force | Out-Null
& $cl /nologo /c /O2 /Oi /GS- /GR- /EHs-c- /Zl /utf-8 "/Fo$object" $source
if ($LASTEXITCODE -ne 0) { throw "cl.exe failed with exit code $LASTEXITCODE" }

& $link /nologo /dll /nodefaultlib /machine:x64 /entry:DllMainCRTStartup "/out:$dll" $object
if ($LASTEXITCODE -ne 0) { throw "link.exe failed with exit code $LASTEXITCODE" }

Write-Host $dll
