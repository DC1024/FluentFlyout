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
$primary = $secondary = $null
try {
    $stage = 'cold start'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $primary = [Diagnostics.Process]::Start($info)
    $readyMessage = 'Application startup completed. Minimized: True'
    $duplicateMessage = 'Existing instance detected; minimized launch: True'
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        if ($primary.HasExited) { throw "Cold start failed with exit code $($primary.ExitCode)." }
        $ready = Test-FlyoutLaunchLog $readyMessage $primary.Id
        if ($ready) { break }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$ready) { throw 'The application never completed initialization.' }
    $coldMs = $timer.ElapsedMilliseconds

    $stage = 'second minimized launch'
    $timer.Restart()
    $secondary = [Diagnostics.Process]::Start($info)
    if (!$secondary.WaitForExit(15000)) {
        throw "Duplicate launch timed out after $($timer.ElapsedMilliseconds) ms. Cold start took $coldMs ms."
    }
    $duplicateMs = $timer.ElapsedMilliseconds
    if ($secondary.ExitCode -ne 0) {
        throw "Duplicate exited with code $($secondary.ExitCode) after $duplicateMs ms. Cold start took $coldMs ms."
    }
    if (!(Test-FlyoutLaunchLog $duplicateMessage $secondary.Id)) {
        throw 'No confirmation that the duplicate followed the silent activation path.'
    }
    if ((Test-FlyoutLaunchLog $readyMessage $secondary.Id) -or (Test-FlyoutLaunchLog $duplicateMessage $primary.Id)) {
        throw 'The primary and duplicate launch paths were not exclusive.'
    }
    Start-Sleep -Milliseconds 750
    $primary.Refresh()
    if ($primary.HasExited -or $primary.MainWindowHandle -ne [IntPtr]::Zero) {
        throw 'The primary instance exited or displayed a window after a minimized launch.'
    }
    if (Test-FlyoutStartupEntry) { throw 'An unwanted logon entry was written.' }
    Write-Output "::notice::Portable EXE $env:RUNNER_ARCH cold start, duplicate minimized launch and disabled autostart OK (cold $coldMs ms, duplicate $duplicateMs ms)"
}
catch {
    $detail = Get-ChildItem $profileDir -Filter 'logs.*.txt' | Get-Content -ErrorAction SilentlyContinue |
        Select-String '\|(FATAL|ERROR)\||Existing instance detected|Starting FluentFlyout MainWindow|Application startup completed|Registered for application restart' |
        Select-Object -Last 10
    throw "$($_.Exception.Message) $($detail -join ' ')"
}
finally {
    foreach ($child in @($secondary, $primary)) {
        if ($null -eq $child) { continue }
        if (!$child.HasExited) { $child.Kill() }
        $child.Dispose()
    }
}