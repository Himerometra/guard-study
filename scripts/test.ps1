param([switch] $SkipBuild, [ValidatePattern('^[\p{L}\p{N}_-]+$')][string] $ReleaseName = '卫戍补课-portable',
    [string] $ReferenceFrame, [string] $ClientRect, [switch] $FrameOnly,
    [string] $TeamOwnFrame, [string] $TeamOwnRect, [string] $TeamWatchFrame, [string] $TeamWatchRect)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'local.ps1')
$env:GUARDSTUDY_REFERENCE_FRAME = $ReferenceFrame
$env:GUARDSTUDY_REFERENCE_CLIENT_RECT = $ClientRect
$env:GUARDSTUDY_TEAM_OWN = $TeamOwnFrame
$env:GUARDSTUDY_TEAM_OWN_RECT = $TeamOwnRect
$env:GUARDSTUDY_TEAM_WATCH = $TeamWatchFrame
$env:GUARDSTUDY_TEAM_WATCH_RECT = $TeamWatchRect
if (!$SkipBuild) { & (Join-Path $PSScriptRoot 'build.ps1') -ReleaseName $ReleaseName }
$portable = Join-Path $ProjectRoot "dist\$ReleaseName"
$exe = Join-Path $portable '卫戍补课.exe'
function Invoke-AcceptanceProcess([string] $Mode) {
    $process = Start-Process -FilePath $exe -WorkingDirectory $portable -ArgumentList $Mode -WindowStyle Hidden -PassThru
    if (!$process.WaitForExit(30000)) { throw '验收进程仍在运行，可能在等待桌面或权限。' }
    return $process.ExitCode
}
if ($FrameOnly) {
    if (!$ReferenceFrame) { throw '-FrameOnly 需要 -ReferenceFrame' }
    $exitCode = Invoke-AcceptanceProcess '--self-test-frame'
} else {
    $exitCode = Invoke-AcceptanceProcess '--self-test'
    if ($exitCode -eq 0) { $exitCode = Invoke-AcceptanceProcess '--self-test-restart' }
}
$log = Join-Path $portable 'data-test\result.txt'
if (Test-Path -LiteralPath $log) {
    $results = Join-Path $ProjectRoot 'test-results'
    New-Item -ItemType Directory -Path $results -Force | Out-Null
    $resultName = if ($FrameOnly) { 'stronghold-reference.txt' } else { 'windows-acceptance.txt' }
    Copy-Item -LiteralPath $log -Destination (Join-Path $results $resultName) -Force
    Get-Content -LiteralPath $log
}
if ($exitCode) { throw "验收失败 ($exitCode)" }
