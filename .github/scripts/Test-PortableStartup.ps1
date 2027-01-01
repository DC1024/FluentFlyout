# Exercise the actual Windows apphost on a fresh GitHub-hosted VM.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory)

$ErrorActionPreference = 'Stop'
$stage = 'prepare profile'
trap {
    $message = "Line $($_.InvocationInfo.ScriptLineNumber) during $stage. $($_.Exception.Message)"
    Write-Host "::error title=Portable startup::$($message.Replace('%', '%25'))"
    exit 1
}
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This test requires a disposable GitHub-hosted runner profile.'
}
$profileDir = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'FluentFlyout'
$settings = Join-Path $profileDir settings.xml
function Test-FlyoutStartupEntry {
    # Get-ItemPropertyValue can throw for a missing property even with SilentlyContinue.
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Run')
    if ($null -eq $key) { return $false }
    try { return $key.GetValueNames() -contains 'FluentFlyout' }
    finally { $key.Dispose() }
}
function Test-FlyoutLaunchLog([string]$Message, [int]$ProcessId) {
    # -Quiet emits one Boolean per file. In PowerShell even @($false, $false)
    # is truthy. Count actual matches and ignore logs from earlier processes.
    $hits = Get-ChildItem -LiteralPath $profileDir -File -Filter 'logs.*.txt' |
        Select-String -SimpleMatch "$Message. PID=$ProcessId." -List
    return $null -ne $hits
}
if ((Test-Path -LiteralPath $settings) -or (Test-FlyoutStartupEntry)) {
    throw 'Refusing to replace an existing FluentFlyout profile or logon entry.'
}
New-Item -ItemType Directory -Path $profileDir -Force | Out-Null
@'
<UserSettings>
  <Startup>false</Startup>
  <AnonymousTelemetryAllowed>false</AnonymousTelemetryAllowed>
  <ShowUpdateNotifications>false</ShowUpdateNotifications>
</UserSettings>
'@ | Set-Content -Path $settings -Encoding utf8

$info = [Diagnostics.ProcessStartInfo]::new((Join-Path $Directory 'FluentFlyoutLyrics.exe'))
$info.WorkingDirectory = $Directory
$info.UseShellExecute = $false
$info.ArgumentList.Add('--minimized')
# Exercise the offline path without calling the update or experiment services.
$info.Environment['HTTPS_PROXY'] = 'http://127.0.0.1:1'
$info.Environment['HTTP_PROXY'] = 'http://127.0.0.1:1'
$info.Environment['NO_PROXY'] = ''
$readyMessage = 'Application startup completed. Minimized: True'
$duplicateMessage = 'Existing instance detected; minimized launch: True'
$registrationMessage = 'Registered for application restart after an update'
function Assert-Duplicate([Diagnostics.Process]$Process, [bool]$Minimized) {
    if ($Process.ExitCode -ne 0) { throw "Duplicate exited with code $($Process.ExitCode)." }
    if (!(Test-FlyoutLaunchLog "Existing instance detected; minimized launch: $Minimized" $Process.Id) -or
        (Test-FlyoutLaunchLog "Application startup completed. Minimized: $Minimized" $Process.Id)) {
        throw "PID $($Process.Id) did not follow the expected duplicate path (minimized=$Minimized)."
    }
    if (Test-FlyoutLaunchLog $registrationMessage $Process.Id) {
        throw "Duplicate PID $($Process.Id) registered for application restart."
    }
}
$first = $second = $secondary = $manual = $null
try {
    # Start both apphosts before waiting for any readiness signal. The second
    # process may win the mutex, especially on a busy ARM64 runner.
    $stage = 'concurrent cold start'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $first = [Diagnostics.Process]::Start($info)
    $second = [Diagnostics.Process]::Start($info)
    while (!$first.HasExited -and !$second.HasExited) {
        if ($timer.ElapsedMilliseconds -ge 15000) { throw 'Neither concurrent instance exited within 15 seconds.' }
        Start-Sleep -Milliseconds 100
    }
    $electionMs = $timer.ElapsedMilliseconds
    if ($first.HasExited) { $primary = $second; $duplicate = $first }
    else { $primary = $first; $duplicate = $second }
    Assert-Duplicate $duplicate $true

    $stage = 'primary initialization'
    do {
        if ($primary.HasExited) { throw "Cold start failed with exit code $($primary.ExitCode)." }
        $ready = Test-FlyoutLaunchLog $readyMessage $primary.Id
        if ($ready) { break }
        Start-Sleep -Milliseconds 250
    } while ($timer.ElapsedMilliseconds -lt 45000)
    if (!$ready) { throw 'The application never completed initialization.' }
    $coldMs = $timer.ElapsedMilliseconds

    $stage = 'second minimized launch'
    $timer.Restart()
    $secondary = [Diagnostics.Process]::Start($info)
    if (!$secondary.WaitForExit(15000)) {
        throw "Duplicate launch timed out after $($timer.ElapsedMilliseconds) ms. Cold start took $coldMs ms."
    }
    $duplicateMs = $timer.ElapsedMilliseconds
    Assert-Duplicate $secondary $true
    if (Test-FlyoutLaunchLog $duplicateMessage $primary.Id) { throw 'Primary also logged a duplicate activation.' }
    Start-Sleep -Milliseconds 750
    $primary.Refresh()
    if ($primary.HasExited -or $primary.MainWindowHandle -ne [IntPtr]::Zero) {
        throw 'The primary instance exited or displayed a window after a minimized launch.'
    }
    if (Test-FlyoutStartupEntry) { throw 'An unwanted logon entry was written.' }
    if (!(Test-FlyoutLaunchLog $registrationMessage $primary.Id)) {
        throw "Primary PID $($primary.Id) did not register for application restart."
    }

    # An explicit double-click must still reach the listener on the same primary.
    $stage = 'manual activation'
    $info.ArgumentList.Clear()
    $manual = [Diagnostics.Process]::Start($info)
    if (!$manual.WaitForExit(15000)) { throw 'Manual duplicate did not exit within 15 seconds.' }
    Assert-Duplicate $manual $false
    $timer.Restart()
    do {
        $primary.Refresh()
        if ($primary.HasExited) { throw 'Manual activation terminated the original instance.' }
        if ($primary.MainWindowHandle -ne [IntPtr]::Zero -and $primary.MainWindowTitle -eq 'FluentFlyout Lyrics') { break }
        if ($timer.ElapsedMilliseconds -ge 15000) { throw 'The primary did not display the settings window.' }
        Start-Sleep -Milliseconds 100
    } while ($true)
    if (Test-FlyoutStartupEntry) { throw 'Opening settings enabled an unwanted logon entry.' }
    Write-Output "::notice::Manual launch $($manual.Id) opened settings on primary $($primary.Id)"
    Write-Output "::notice::Concurrent $env:RUNNER_ARCH winner $($primary.Id), silent exit $($duplicate.Id) in $electionMs ms, warm duplicate $($secondary.Id), one restart registration"
    Write-Output "::notice::Portable EXE $env:RUNNER_ARCH cold start, duplicate minimized launch and disabled autostart OK (cold $coldMs ms, duplicate $duplicateMs ms)"
}
catch {
    $detail = Get-ChildItem $profileDir -Filter 'logs.*.txt' | Get-Content -ErrorAction SilentlyContinue |
        Select-String '\|(FATAL|ERROR)\||Existing instance detected|Starting FluentFlyout MainWindow|Application startup completed|Registered for application restart' |
        Select-Object -Last 10
    throw "$($_.Exception.Message) $($detail -join ' ')"
}
finally {
    foreach ($child in @($manual, $secondary, $second, $first)) {
        if ($null -eq $child) { continue }
        if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() }
        $child.Dispose()
    }
}