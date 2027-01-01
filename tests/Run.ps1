#Requires -Version 7.2
# Run after a Debug build. Each suite gets its own in-memory abuse counters.
param([string]$Server = "$PSScriptRoot/../bin/Debug/net10.0-windows/RelayHub.exe", [int]$Port = 41942)
$ErrorActionPreference = 'Stop'
foreach ($test in 'groups','groups120','fields','direct','rooms','expiry') {
    if (Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue) { throw "Port $Port already in use" }
    $process = Start-Process -FilePath $Server -ArgumentList "--headless --port $Port --seconds 200" -WindowStyle Hidden -PassThru
    try {
        for ($i=0; $i -lt 30; $i++) {
            if ($process.HasExited) { throw "Server exited before $test" }
            if (Get-NetTCPConnection -State Listen -LocalPort $Port -OwningProcess $process.Id -ErrorAction SilentlyContinue) { break }
            Start-Sleep -Milliseconds 250
        }
        if ($i -eq 30) { throw 'Listener timeout' }
        node "$PSScriptRoot/$test.cjs" $Port
        if ($LASTEXITCODE) { throw "Failed $test" }
    } finally {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
    $Port++
}
