param([Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'local.ps1')
$vsWhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = if (Test-Path -LiteralPath $vsWhere) {
    & $vsWhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
}
if (!$vs -and (Test-Path -LiteralPath 'H:\vs\VC\Tools\MSVC')) { $vs = 'H:\vs' }
if (!$vs) { throw '找不到 Visual C++ x64 编译器。' }
$vc = Get-ChildItem -LiteralPath (Join-Path $vs 'VC\Tools\MSVC') -Directory | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$kit = Get-ChildItem -LiteralPath (Join-Path $sdk 'Include') -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'cppwinrt\winrt\Windows.Graphics.Capture.h') } | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$vc -or !$kit) { throw '找不到 Visual C++ x64 和包含 C++/WinRT 的 Windows SDK。' }
$compiler = Join-Path $vc.FullName 'bin\Hostx64\x64\cl.exe'
$env:INCLUDE = (@((Join-Path $vc.FullName 'include')) + @('ucrt','shared','um','winrt','cppwinrt' | ForEach-Object { Join-Path $kit.FullName $_ })) -join ';'
$env:LIB = (@((Join-Path $vc.FullName 'lib\x64')) + @('ucrt','um' | ForEach-Object { Join-Path $sdk "Lib\$($kit.Name)\$_\x64" })) -join ';'
$obj = Join-Path $Local 'capture-native'
New-Item -ItemType Directory -Path $obj -Force | Out-Null
$dll = Join-Path $OutputDirectory 'GuardStudy.Capture.dll'
$flags = @('/nologo','/LD','/MT','/EHsc','/std:c++17','/utf-8','/O2','/DWIN32_LEAN_AND_MEAN','/DNOMINMAX')
& $compiler @flags (Join-Path $ProjectRoot 'src\Vision\capture.cpp') "/Fo$obj\capture.obj" "/Fe$dll" /link "/IMPLIB:$obj\capture.lib" /INCREMENTAL:NO /Brepro d3d11.lib dwmapi.lib user32.lib windowsapp.lib mfplat.lib mfreadwrite.lib mfuuid.lib ole32.lib
if ($LASTEXITCODE) { throw "捕获模块编译失败 ($LASTEXITCODE)" }
