# Launches the published app, checks it starts and stays up, and captures screenshots
# (light and dark theme). If the app supports the automated walkthrough (--snapshot-dir), it runs
# that too and fails the build when any walkthrough check fails.
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$OutDir,
    # Also run the in-app automated walkthrough (--snapshot-dir).
    [switch]$Walkthrough
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $OutDir | Out-Null
$exePath = Resolve-Path $Exe
$capture = Join-Path $PSScriptRoot 'capture-screen.ps1'

function Show-CrashDetails {
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-15) } -ErrorAction SilentlyContinue |
        Where-Object { $_.ProviderName -in '.NET Runtime', 'Application Error', 'Windows Error Reporting' } |
        Select-Object -First 5 | ForEach-Object { Write-Host "---- $($_.ProviderName) ----"; Write-Host $_.Message }
    $logs = Join-Path $env:LOCALAPPDATA 'Wheelhouse\Logs'
    if (Test-Path $logs) { Get-ChildItem $logs -File | ForEach-Object { Write-Host "---- $($_.Name) ----"; Get-Content $_.FullName -Tail 80 } }
}

function Start-Wheelhouse([string[]]$Arguments, [int]$TimeoutSeconds = 90) {
    $p = Start-Process -FilePath $exePath -ArgumentList $Arguments -PassThru
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $p.Refresh()
        if ($p.HasExited) { Show-CrashDetails; throw "Wheelhouse exited during start-up (code $($p.ExitCode))." }
        if ($p.MainWindowHandle -ne 0) { return $p }
        Start-Sleep -Milliseconds 500
    }
    Show-CrashDetails
    throw "Wheelhouse showed no window within $TimeoutSeconds s."
}

function Stop-Wheelhouse($p) {
    if ($p.HasExited) { return }
    $p.CloseMainWindow() | Out-Null
    if (-not $p.WaitForExit(15000)) { Stop-Process -Id $p.Id -Force }
}

foreach ($theme in 'light', 'dark') {
    $p = Start-Wheelhouse @('--theme', $theme)
    Start-Sleep -Seconds 6
    & $capture -Path (Join-Path $OutDir "launch-$theme.png")
    $p.Refresh()
    if ($p.HasExited) { Show-CrashDetails; throw "Wheelhouse crashed after start-up ($theme)." }
    Stop-Wheelhouse $p
}

if (-not $Walkthrough) { return }

# Automated walkthrough (drives the real app, writes log.txt and screenshots into the folder, then
# exits with 0, or 1 when a check failed).
$shots = Join-Path $OutDir 'walkthrough'
New-Item -ItemType Directory -Force $shots | Out-Null
$p = Start-Process -FilePath $exePath -ArgumentList @('--snapshot-dir', "`"$shots`"") -PassThru
$null = $p.Handle # keeps the exit code readable once the process has ended
if (-not $p.WaitForExit(600000)) { & $capture -Path (Join-Path $OutDir 'walkthrough-timeout.png'); Stop-Process -Id $p.Id -Force; throw 'Walkthrough timed out.' }
$exitCode = $p.ExitCode
Write-Host "Walkthrough exited with code $exitCode."
Get-ChildItem $shots -File | Format-Table Name, Length
$log = Join-Path $shots 'log.txt'
if (Test-Path $log) {
    Get-Content $log
    if (Select-String -Path $log -Pattern '^FAIL' -Quiet) { throw 'Walkthrough reported failures (see log above).' }
    if (-not (Select-String -Path $log -Pattern '^DONE' -Quiet)) { Show-CrashDetails; throw 'Walkthrough did not finish.' }
    if ($exitCode -is [int] -and $exitCode -ne 0) { Show-CrashDetails; throw "Walkthrough exited with code $exitCode." }
} else {
    Show-CrashDetails
    throw 'The walkthrough wrote no log.txt.'
}
