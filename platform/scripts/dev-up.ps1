# Dựng môi trường dev cục bộ: build, chạy Control Plane (DevTools bật), enroll và approve hai Worker (interactive, background).
# Dùng: pwsh -NoProfile -File platform/scripts/dev-up.ps1 [-DataDir <dir>] [-SkipBuild]
#       pwsh -NoProfile -File platform/scripts/dev-up.ps1 -Stop     # dừng các process đã dựng
param(
    [string]$DataDir = (Join-Path $env:LOCALAPPDATA 'ToolBox\platform\dev'),
    [switch]$SkipBuild,
    [switch]$Stop
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$platformRoot = Split-Path -Parent $PSScriptRoot
$httpUrl = 'http://127.0.0.1:7820'; $grpcUrl = 'http://127.0.0.1:7821'
$cpDir = Join-Path $DataDir 'control-plane'
$pidFile = Join-Path $DataDir 'dev-up.pids'
New-Item -ItemType Directory -Force -Path $DataDir | Out-Null

if ($Stop) {
    if (Test-Path $pidFile) {
        foreach ($p in Get-Content $pidFile) { if ($p -match '^\d+$') { & taskkill.exe /PID $p /T /F 2>&1 | Out-Null } }
        Remove-Item $pidFile -Force
        Write-Host 'Đã dừng Control Plane và Worker.'
    }
    else { Write-Host 'Không có process nào do dev-up dựng.' }
    return
}

if (-not $SkipBuild) {
    & dotnet build (Join-Path $platformRoot 'src\ToolBox.ControlPlane\ToolBox.ControlPlane.csproj') -c Debug --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build ControlPlane thất bại' }
    & dotnet build (Join-Path $platformRoot 'src\ToolBox.Cli\ToolBox.Cli.csproj') -c Debug --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build Cli thất bại' }
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'cargo.ps1') build --workspace
    if ($LASTEXITCODE -ne 0) { throw 'cargo build thất bại' }
}

$dll = Join-Path $platformRoot 'src\ToolBox.ControlPlane\bin\Debug\net10.0\ToolBox.ControlPlane.dll'
$workerExe = Join-Path $platformRoot 'worker\target\debug\toolbox-worker.exe'
foreach ($f in $dll, $workerExe) { if (-not (Test-Path $f)) { throw "thiếu $f (bỏ -SkipBuild)" } }

$healthy = { try { (Invoke-WebRequest "$httpUrl/api/v1/health" -TimeoutSec 2 -SkipHttpErrorCheck).StatusCode -eq 200 } catch { $false } }
if (& $healthy) { throw 'Cổng 7820 đang có Control Plane chạy. Chạy dev-up.ps1 -Stop hoặc dừng nó trước.' }

$env:ControlPlane__DataDir = $cpDir
$env:ControlPlane__DevTools = 'true'
$pids = @()
$cp = Start-Process dotnet -ArgumentList @($dll) -WorkingDirectory (Split-Path $dll) -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $DataDir 'controlplane.out.log') -RedirectStandardError (Join-Path $DataDir 'controlplane.err.log')
$pids += $cp.Id
try {
    $deadline = (Get-Date).AddSeconds(40)
    while (-not (& $healthy)) {
        if ($cp.HasExited) { throw "Control Plane thoát sớm (exit $($cp.ExitCode)); xem $DataDir\controlplane.err.log" }
        if ((Get-Date) -gt $deadline) { throw 'Control Plane không lên trong 40 s' }
        Start-Sleep -Milliseconds 300
    }
    $keys = @{}
    foreach ($line in Get-Content (Join-Path $cpDir 'dev-keys.txt')) {
        $k, $v = $line -split '=', 2
        if ($v) { $keys[$k] = $v }
    }
    $h = @{ 'X-Api-Key' = $keys['local-user'] }

    # Hai Worker (interactive và background) để chạy được workflow mẫu diamond-demo (bước b cần context background).
    foreach ($ctx in 'interactive', 'background') {
        $wd = Join-Path $DataDir "worker-$ctx"
        if (-not (Test-Path (Join-Path $wd 'identity.json'))) {
            $before = @(Invoke-RestMethod "$httpUrl/api/v1/enrollments?status=pending" -Headers $h | ForEach-Object { $_.id })
            $tok = (Invoke-RestMethod "$httpUrl/api/v1/enrollment-tokens" -Method Post -Headers $h -ContentType 'application/json' -Body '{"ttlMinutes":15,"maxUses":1}').token
            $en = Start-Process $workerExe -ArgumentList @('enroll', '--server', $grpcUrl, '--token', $tok, '--context', $ctx, '--data-dir', $wd, '--wait-seconds', '60') `
                -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $DataDir "enroll-$ctx.out.log") -RedirectStandardError (Join-Path $DataDir "enroll-$ctx.err.log")
            $null = $en.Handle
            $pending = $null
            $deadline = (Get-Date).AddSeconds(30)
            while (-not $pending -and (Get-Date) -lt $deadline) {
                $pending = Invoke-RestMethod "$httpUrl/api/v1/enrollments?status=pending" -Headers $h | Where-Object { $_.id -notin $before } | Select-Object -First 1
                if (-not $pending) { Start-Sleep -Milliseconds 300 }
            }
            if (-not $pending) { throw "Không thấy enrollment pending ($ctx)" }
            Invoke-RestMethod "$httpUrl/api/v1/enrollments/$($pending.id)/approve" -Method Post -Headers $h | Out-Null
            if (-not $en.WaitForExit(30000) -or $en.ExitCode -ne 0) { throw "Worker $ctx enroll thất bại; xem enroll-$ctx.err.log" }
        }
        $w = Start-Process $workerExe -ArgumentList @('run', '--data-dir', $wd) -PassThru -WindowStyle Hidden `
            -RedirectStandardOutput (Join-Path $DataDir "worker-$ctx.out.log") -RedirectStandardError (Join-Path $DataDir "worker-$ctx.err.log")
        $pids += $w.Id
    }
}
catch {
    foreach ($p in $pids) { & taskkill.exe /PID $p /T /F 2>&1 | Out-Null }
    throw
}
Set-Content -Path $pidFile -Value $pids

Write-Host ''
Write-Host "Dashboard : $httpUrl"
Write-Host "gRPC      : $grpcUrl (Worker)"
Write-Host "Human key : $($keys['local-user'])   (dán vào dashboard hoặc TOOLBOX_KEY)"
Write-Host "Agent key : $($keys['local-agent'])"
Write-Host "Data      : $DataDir"
Write-Host "CLI       : `$env:TOOLBOX_KEY='<key>'; dotnet $(Join-Path $platformRoot 'src\ToolBox.Cli\bin\Debug\net10.0\tbx.dll') workers"
Write-Host 'Dừng      : pwsh -NoProfile -File platform/scripts/dev-up.ps1 -Stop'
