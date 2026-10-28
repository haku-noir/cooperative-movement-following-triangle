param(
    [string]$UnityExe = 'C:\Program Files\Unity\Hub\Editor\6000.3.24f1\Editor\Unity.exe'
)
$ErrorActionPreference = 'Stop'
$taskProject = Split-Path -Parent $PSScriptRoot
$taskLogs = Join-Path $taskProject 'Logs'
New-Item -ItemType Directory -Path $taskLogs -Force | Out-Null
& (Join-Path $PSScriptRoot 'Install-RebocapSdk.ps1') -Check

function Invoke-UnityCheck([string]$Label, [string[]]$ExtraArguments) {
    $taskLog = Join-Path $taskLogs ($Label + '.log')
    $taskArguments = @('-batchmode', '-projectPath', ('"' + $taskProject + '"'), '-logFile', ('"' + $taskLog + '"')) + $ExtraArguments
    $taskProcess = Start-Process -FilePath $UnityExe -ArgumentList $taskArguments -WorkingDirectory $taskProject -WindowStyle Hidden -PassThru
    $taskDeadline = [DateTime]::UtcNow.AddMinutes(10)
    while (-not $taskProcess.WaitForExit(1000)) {
        if ([DateTime]::UtcNow -gt $taskDeadline) {
            Stop-Process -Id $taskProcess.Id
            throw "$Label timed out; see $taskLog"
        }
    }
    $taskProcess.Refresh()
    if ($taskProcess.ExitCode -ne 0) { throw "$Label failed with exit code $($taskProcess.ExitCode); see $taskLog" }
    $taskFailures = Select-String -LiteralPath $taskLog -Pattern 'error CS\d+|Shader error|^.*Exception:|BuildFailedException'
    if ($taskFailures) { throw "$Label logged an error; see $taskLog" }
    Write-Output "$Label passed"
}

$taskTestResults = Join-Path $taskLogs 'editmode-verified.xml'
Invoke-UnityCheck 'editmode-verified' @('-nographics', '-runTests', '-testPlatform', 'EditMode', '-testResults', ('"' + $taskTestResults + '"'))
[xml]$taskTests = Get-Content -LiteralPath $taskTestResults -Raw
if ($taskTests.'test-run'.result -ne 'Passed' -or [int]$taskTests.'test-run'.total -lt 1) { throw 'EditMode test results did not pass.' }
Invoke-UnityCheck 'smoke-verified' @('-executeMethod', 'FullBodyFollow.Editor.SceneBuilder.RunBatchSmoke')
$taskSmoke = Get-Content -LiteralPath (Join-Path $taskLogs 'quick-check-result.json') -Raw | ConvertFrom-Json
if (-not $taskSmoke.success) { throw $taskSmoke.message }
Invoke-UnityCheck 'build-verified' @('-quit', '-buildTarget', 'Win64', '-executeMethod', 'FullBodyFollow.Editor.SceneBuilder.BuildWindows')
$taskPlugin = Join-Path $taskProject 'Builds\Windows\FullBodyFollow_Data\Plugins\x86_64\rebocap_ws_sdk.dll'
if (-not (Test-Path -LiteralPath $taskPlugin)) { throw 'REBOCAP native DLL missing from player.' }
@{
    verified_utc = [DateTime]::UtcNow.ToString('O')
    editmode_tests = [int]$taskTests.'test-run'.total
    editmode_result = $taskTests.'test-run'.result
    smoke = $taskSmoke
    windows_build = 'Succeeded'
    hardware_verified = $false
} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $taskLogs 'validation-summary.json') -Encoding utf8
Write-Output 'Software validation complete. Hardware checks are separate.'
