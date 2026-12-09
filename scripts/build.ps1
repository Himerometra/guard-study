param([string] $Compiler, [switch] $Zip, [ValidatePattern('^[\p{L}\p{N}_-]+$')][string] $ReleaseName = '卫戍补课-portable')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'local.ps1')
$vsWhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (!$Compiler -and (Test-Path -LiteralPath $vsWhere)) {
    $Compiler = & $vsWhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\Roslyn\csc.exe' | Select-Object -First 1
}
if (!$Compiler -and (Test-Path -LiteralPath 'H:\vs\MSBuild\Current\Bin\Roslyn\csc.exe')) {
    $Compiler = 'H:\vs\MSBuild\Current\Bin\Roslyn\csc.exe'
}
if (!$Compiler -or !(Test-Path -LiteralPath $Compiler)) { throw '请用 -Compiler 指定已有 Visual Studio Roslyn csc.exe。' }
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$assemblyNames = @('mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.Runtime.Serialization', 'System.Xml', 'System.Windows.Forms', 'System.Xaml', 'WindowsBase', 'PresentationCore', 'PresentationFramework', 'UIAutomationTypes', 'UIAutomationProvider', 'Accessibility', 'Microsoft.CSharp')
$references = foreach ($name in $assemblyNames) {
    $path = Join-Path $framework "$name.dll"
    if (!(Test-Path -LiteralPath $path)) { $path = Join-Path $framework "WPF\$name.dll" }
    '/reference:' + $path
}
$release = Join-Path $ProjectRoot "dist\$ReleaseName"
New-Item -ItemType Directory -Path $release -Force | Out-Null
$exe = Join-Path $release '卫戍补课.exe'
$source = Get-ChildItem -LiteralPath (Join-Path $ProjectRoot 'src') -Filter '*.cs' -Recurse -File | ForEach-Object FullName
$manifest = Join-Path $ProjectRoot 'src\app.manifest'
& $Compiler /noconfig /nostdlib+ /nologo /utf8output /codepage:65001 /langversion:latest /nullable:annotations /target:winexe /platform:x64 /optimize+ /deterministic+ /unsafe+ "/win32manifest:$manifest" "/out:$exe" @references @source
if ($LASTEXITCODE) { throw "编译失败 ($LASTEXITCODE)" }
$captureBuild = Join-Path $PSScriptRoot 'build-capture.ps1'
if (Test-Path -LiteralPath $captureBuild) { & $captureBuild -OutputDirectory $release }
& (Join-Path $PSScriptRoot 'build-ocr.ps1') -OutputDirectory $release
Copy-Item -LiteralPath (Join-Path $ProjectRoot 'src\App.config') -Destination "$exe.config" -Force
foreach ($item in 'wordlists','replays','docs','README.md','RELEASE_NOTES.md') {
    $path = Join-Path $ProjectRoot $item
    if (Test-Path -LiteralPath $path) { Copy-Item -LiteralPath $path -Destination $release -Recurse -Force }
}
$fixtures = Join-Path $ProjectRoot 'tests\fixtures'
if (Test-Path -LiteralPath $fixtures) {
    $testFolder = Join-Path $release 'tests'
    New-Item -ItemType Directory -Path $testFolder -Force | Out-Null
    Copy-Item -LiteralPath $fixtures -Destination $testFolder -Recurse -Force
}
Copy-Item -LiteralPath (Join-Path $ProjectRoot 'installer\RunSelfTest.cmd') -Destination (Join-Path $release 'RunSelfTest.cmd') -Force
Copy-Item -LiteralPath (Join-Path $ProjectRoot 'docs\USER_GUIDE.md') -Destination (Join-Path $release '使用说明.md') -Force
$installerDocs = Join-Path $release 'installer'
New-Item -ItemType Directory -Path $installerDocs -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $ProjectRoot 'installer\README.md') -Destination $installerDocs -Force
if ($Zip) {
    $zipItems = Get-ChildItem -LiteralPath $release | Where-Object Name -notin 'data','data-test'
    Compress-Archive -LiteralPath $zipItems.FullName -DestinationPath (Join-Path $ProjectRoot "dist\$ReleaseName.zip") -Force
}
Write-Output $exe
