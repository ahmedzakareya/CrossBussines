# CrossBuy AI service — keep it running (owner, 2026-11-19).
#
# Voice-message transcription and call summaries live in this service; when it is down they answer "not available".
# A reboot used to stop it until someone started it by hand. This launcher is what the Windows logon task runs
# (tools\install_ai_autostart.ps1): it starts uvicorn from the project's own virtual environment, on loopback only,
# and starts it again if it ever exits (a crash must not leave transcription off until the next reboot).
#
# It refuses to start a second copy: if something already answers /health on the port, it waits and checks again.
param([int]$Port = 8000)

$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
$python = Join-Path $root '.venv\Scripts\python.exe'
$logDir = Join-Path $root 'data\logs'
New-Item -ItemType Directory -Force $logDir | Out-Null

function Test-Up([int]$Seconds = 3) {
    try { (Invoke-WebRequest -UseBasicParsing -TimeoutSec $Seconds "http://127.0.0.1:$Port/health").StatusCode -eq 200 } catch { $false }
}

# A HUNG SERVICE IS RESTARTED TOO, NOT ONLY AN EXITED ONE (2026-12-10). On a machine out of memory the service stopped
# answering /health while its process stayed alive, and WaitForExit() waited on it forever: transcription, captions
# and sentence understanding were all off until someone noticed. Now the live process is asked every minute; three
# missed answers in a row restart it. Startup is slow under load (five minutes was measured), so misses only count
# once it has answered at least once, or after a fifteen-minute grace.
$MissesToRestart = 3
$StartupGraceMinutes = 15

function Stop-Tree([System.Diagnostics.Process]$proc) {
    # the venv's python.exe is a launcher shim: the real server is its child
    Get-CimInstance Win32_Process -Filter "ParentProcessId=$($proc.Id)" -ErrorAction SilentlyContinue |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
}

while ($true) {
    if (Test-Up) { Start-Sleep -Seconds 60; continue }
    $log = Join-Path $logDir ("ai-" + (Get-Date -Format 'yyyyMMdd') + '.log')
    Add-Content $log ("[" + (Get-Date -Format s) + "] starting uvicorn on 127.0.0.1:$Port")
    $p = Start-Process -FilePath $python -ArgumentList '-m', 'uvicorn', 'app.main:app', '--host', '127.0.0.1', '--port', "$Port" `
        -WorkingDirectory $root -RedirectStandardOutput "$log.out" -RedirectStandardError "$log.err" -WindowStyle Hidden -PassThru
    $started = Get-Date; $answered = $false; $misses = 0
    while (-not $p.WaitForExit(60000)) {
        if (Test-Up 10) { $answered = $true; $misses = 0; continue }
        if (-not $answered -and ((Get-Date) - $started).TotalMinutes -lt $StartupGraceMinutes) { continue }
        $misses++
        if ($misses -ge $MissesToRestart) {
            Add-Content $log ("[" + (Get-Date -Format s) + "] uvicorn alive but not answering /health ($misses checks); stopping it")
            Stop-Tree $p
            break
        }
    }
    Add-Content $log ("[" + (Get-Date -Format s) + "] uvicorn exited with " + $p.ExitCode + "; restarting in 10 s")
    Start-Sleep -Seconds 10
}
