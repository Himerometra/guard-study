$ProjectRoot = Split-Path -Parent $PSScriptRoot
$Local = Join-Path $ProjectRoot '.local'
if ([IO.Path]::GetPathRoot($ProjectRoot) -eq 'C:\') { throw '请把项目放在非 C 盘。' }
$localVariables = @{
    TEMP='temp'; TMP='temp'; DOTNET_CLI_HOME='dotnet'; NUGET_PACKAGES='nuget';
    NUGET_HTTP_CACHE_PATH='nuget-http'; NUGET_PLUGINS_CACHE_PATH='nuget-plugins';
    APPDATA='appdata'; LOCALAPPDATA='localappdata'; USERPROFILE='profile'; XDG_CACHE_HOME='cache'
}
foreach ($entry in $localVariables.GetEnumerator()) {
    $folder = Join-Path $Local $entry.Value
    New-Item -ItemType Directory -Path $folder -Force | Out-Null
    [Environment]::SetEnvironmentVariable($entry.Key, $folder, 'Process')
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:MSBUILDDISABLENODEREUSE = '1'
$env:PYTHONDONTWRITEBYTECODE = '1'
