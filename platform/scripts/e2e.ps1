# E2E của ToolBox Platform G1 (plan §8, E1-E11): process thật, DataDir tạm, Control Plane bật DevTools.
# Dùng: pwsh -NoProfile -File platform/scripts/e2e.ps1 [-SkipBuild]
# Mỗi kịch bản in PASS hoặc "FAIL Ex: lý do"; exit 1 nếu có FAIL. Evidence: platform/artifacts/<ts>/evidence.md
param([switch]$SkipBuild)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$platformRoot = Split-Path -Parent $PSScriptRoot
$ts = Get-Date -Format 'yyyyMMdd-HHmmss'
$work = Join-Path ([IO.Path]::GetTempPath()) "toolbox-e2e-$ts"
$art = Join-Path $platformRoot "artifacts\$ts"
$logs = Join-Path $art 'logs'
New-Item -ItemType Directory -Force -Path $work, $logs | Out-Null

$cpDir = Join-Path $work 'cp'
$wdI = Join-Path $work 'worker-interactive'
$wdB = Join-Path $work 'worker-background'
$cpProj = Join-Path $platformRoot 'src\ToolBox.ControlPlane\ToolBox.ControlPlane.csproj'
$wBin = Join-Path $platformRoot 'worker\target\debug'
$workerExe = Join-Path $wBin 'toolbox-worker.exe'

function Get-FreePort {
    $l = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0); $l.Start()
    $p = $l.LocalEndpoint.Port; $l.Stop(); $p
}
$httpPort = Get-FreePort; $grpcPort = Get-FreePort
$api = "http://127.0.0.1:$httpPort"; $grpc = "http://127.0.0.1:$grpcPort"

$script:procs = [System.Collections.Generic.List[object]]::new()
$script:results = [System.Collections.Generic.List[object]]::new()
$script:notes = [System.Collections.Generic.List[string]]::new()
$script:logSeq = 0
$script:cp = $null

function Start-Proc([string]$File, [string[]]$Args2, [string]$Tag, [string]$Cwd = $platformRoot) {
    $script:logSeq++
    $o = Join-Path $logs ("{0:00}-{1}.out.log" -f $script:logSeq, $Tag)
    $e = Join-Path $logs ("{0:00}-{1}.err.log" -f $script:logSeq, $Tag)
    $p = Start-Process -FilePath $File -ArgumentList $Args2 -WorkingDirectory $Cwd -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput $o -RedirectStandardError $e
    $null = $p.Handle   # giữ handle để đọc ExitCode sau khi thoát
    $script:procs.Add($p)
    [pscustomobject]@{ P = $p; Out = $o; Err = $e }
}

function Read-Log([string]$Path) {
    if (-not (Test-Path $Path)) { return '' }
    $fs = [IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite')
    try { (New-Object IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() }
}

function Stop-Tree([int]$ProcId) { & taskkill.exe /PID $ProcId /T /F 2>&1 | Out-Null }
function Test-Alive([int]$ProcId) { [bool](Get-Process -Id $ProcId -ErrorAction SilentlyContinue) }

function Wait-Until([scriptblock]$Cond, [double]$Seconds, [string]$What, [int]$PollMs = 150) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $Seconds) {
        $v = & $Cond
        if ($v) { return $v }
        Start-Sleep -Milliseconds $PollMs
    }
    throw "timeout ${Seconds}s: $What"
}

function Assert-That($Cond, [string]$Msg) { if (-not $Cond) { throw $Msg } }

function Invoke-Api([string]$Method, [string]$Path, $Body = $null, [string]$Key = $script:UserKey) {
    $h = @{}
    if ($Key) { $h['X-Api-Key'] = $Key }
    $args2 = @{ Uri = "$api/api/v1$Path"; Method = $Method; Headers = $h; SkipHttpErrorCheck = $true; TimeoutSec = 20 }
    if ($null -ne $Body) { $args2.Body = ($Body | ConvertTo-Json -Depth 6 -Compress); $args2.ContentType = 'application/json' }
    $r = Invoke-WebRequest @args2
    $json = $null
    if ($r.Content) { try { $json = $r.Content | ConvertFrom-Json -Depth 20 } catch { } }
    [pscustomobject]@{ Status = [int]$r.StatusCode; Json = $json }
}

function Get-Exec([string]$Id) {
    $r = Invoke-Api GET "/executions/$Id"
    Assert-That ($r.Status -eq 200) "GET execution $Id -> $($r.Status)"
    $r.Json
}

$terminal = @('Succeeded', 'Failed', 'TimedOut', 'Cancelled', 'Expired', 'Denied', 'Rejected', 'ManualReview')
function Wait-State([string]$Id, [string[]]$States, [double]$Seconds = 30) {
    Wait-Until { $e = Get-Exec $Id; if ($States -contains $e.state) { $e } } $Seconds "execution $Id to reach $($States -join '/')"
}

function Submit-Exec($WorkerId, [string]$Action, [hashtable]$Params = @{}, $Extra = @{}, [string]$Key = $script:UserKey) {
    $body = @{ workerId = $WorkerId; actionId = $Action; actionVersion = 1; params = $Params } + $Extra
    Invoke-Api POST '/executions' $body $Key
}

function Start-ControlPlane {
    $env:ControlPlane__DataDir = $cpDir
    $env:ControlPlane__HttpUrl = $api
    $env:ControlPlane__GrpcUrl = $grpc
    $env:ControlPlane__DevTools = 'true'
    $dll = Join-Path $platformRoot 'src\ToolBox.ControlPlane\bin\Debug\net10.0\ToolBox.ControlPlane.dll'
    $script:cp = Start-Proc 'dotnet' @($dll) 'controlplane' (Split-Path $dll)
    Wait-Until { try { (Invoke-WebRequest "$api/api/v1/health" -TimeoutSec 2 -SkipHttpErrorCheck).StatusCode -eq 200 } catch { $false } } 40 'control plane health' | Out-Null
    if (-not $script:UserKey) {
        $keys = @{}
        Get-Content (Join-Path $cpDir 'dev-keys.txt') | ForEach-Object { $k, $v = $_ -split '=', 2; if ($v) { $keys[$k] = $v } }
        $script:UserKey = $keys['local-user']; $script:AgentKey = $keys['local-agent']
    }
}

function Start-Worker([string]$DataDir, [string]$Tag, [string[]]$Extra = @()) {
    Start-Proc $workerExe (@('run', '--data-dir', $DataDir) + $Extra) $Tag
}

function Enroll-Worker([string]$DataDir, [string]$Context, [bool]$Approve) {
    $tok = (Invoke-Api POST '/enrollment-tokens' @{ ttlMinutes = 15; maxUses = 3 }).Json.token
    $before = @((Invoke-Api GET '/enrollments?status=pending').Json | ForEach-Object { $_.id })
    $w = Start-Proc $workerExe @('enroll', '--server', $grpc, '--token', $tok, '--context', $Context, '--data-dir', $DataDir, '--wait-seconds', '90') "enroll-$Context"
    $enr = Wait-Until { (Invoke-Api GET '/enrollments?status=pending').Json | Where-Object { $_.id -notin $before } | Select-Object -First 1 } 30 "pending enrollment ($Context)"
    $d = Invoke-Api POST "/enrollments/$($enr.id)/$(if ($Approve) { 'approve' } else { 'reject' })"
    Assert-That ($d.Status -eq 200) "decide enrollment -> $($d.Status)"
    $null = $w.P.WaitForExit(30000)
    [pscustomobject]@{ Proc = $w.P; Enrollment = $enr; Exit = $(if ($w.P.HasExited) { $w.P.ExitCode } else { -1 }); Log = $w.Out }
}

function Test-Case([string]$Id, [string]$Title, [scriptblock]$Body) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try { & $Body; $ok = $true; $why = '' }
    catch { $ok = $false; $why = ($_.Exception.Message -replace '\s+', ' ') }
    $script:results.Add([pscustomobject]@{ Id = $Id; Title = $Title; Ok = $ok; Why = $why; Sec = [math]::Round($sw.Elapsed.TotalSeconds, 1) })
    if ($ok) { Write-Host "PASS $Id $Title ($([math]::Round($sw.Elapsed.TotalSeconds,1))s)" -ForegroundColor Green }
    else { Write-Host "FAIL ${Id}: $why" -ForegroundColor Red }
}

function Wait-Online([string]$WorkerId) {
    Wait-Until { $w = (Invoke-Api GET "/workers/$WorkerId").Json; if ($w.online -and @($w.capabilities).Count -gt 0) { $w } } 30 "worker $WorkerId online with capabilities"
}

function Get-Pid-Of($Exec) { [int]$Exec.pid }

$exitCode = 1
try {
    Write-Host "== E2E $ts | work=$work | api=$api grpc=$grpc"
    if (-not $SkipBuild) {
        Write-Host 'Build control plane + worker...'
        & dotnet build $cpProj -c Debug --nologo -v q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'dotnet build ControlPlane failed' }
        & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'cargo.ps1') build --workspace | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'cargo build failed' }
    }
    foreach ($f in @($workerExe, (Join-Path $wBin 'toolbox-probe.exe'))) { if (-not (Test-Path $f)) { throw "missing $f" } }

    Start-ControlPlane
    $cpPid = $script:cp.P.Id
    $wI = $null; $wB = $null; $ex = @{}

    # ---------------------------------------------------------------- E1
    Test-Case 'E1' 'Enroll 2 Worker (interactive, background), enroll thứ 3 bị reject' {
        $i = Enroll-Worker $wdI 'interactive' $true
        Assert-That ($i.Exit -eq 0) "interactive enroll exit $($i.Exit)"
        $b = Enroll-Worker $wdB 'background' $true
        Assert-That ($b.Exit -eq 0) "background enroll exit $($b.Exit)"
        $script:idI = ((Get-Content (Join-Path $wdI 'identity.json') -Raw) | ConvertFrom-Json).workerId
        $script:idB = ((Get-Content (Join-Path $wdB 'identity.json') -Raw) | ConvertFrom-Json).workerId
        $r = Enroll-Worker (Join-Path $work 'worker-rejected') 'interactive' $false
        Assert-That ($r.Exit -ne 0) "rejected worker must exit != 0 (got $($r.Exit))"
        Assert-That (-not (Test-Path (Join-Path $work 'worker-rejected\identity.json'))) 'rejected worker must not have identity.json'
        $script:rejectExit = $r.Exit
    }
    $idI = $script:idI; $idB = $script:idB
    $script:wI = Start-Worker $wdI 'worker-interactive'
    $script:wB = Start-Worker $wdB 'worker-background'

    # ---------------------------------------------------------------- E2
    Test-Case 'E2' '/workers: 2 workerId khác nhau, cùng hostId, đúng context, online, có capability' {
        $a = Wait-Online $idI; $b = Wait-Online $idB
        Assert-That ($a.id -ne $b.id) 'workerId trùng'
        Assert-That ($a.hostId -eq $b.hostId) "hostId khác nhau: $($a.hostId) / $($b.hostId)"
        Assert-That ($a.context -match 'interactive' -and $b.context -match 'background') "context sai: $($a.context) / $($b.context)"
        $all = (Invoke-Api GET '/workers').Json
        Assert-That (@($all).Count -eq 2) "kỳ vọng 2 worker, có $(@($all).Count)"
        $script:capCount = @($a.capabilities).Count
    }

    # ---------------------------------------------------------------- E3
    Test-Case 'E3' 'probe.identity: ppid == worker.lastPid, khác PID Control Plane, log hai phía có execution id' {
        $r = Submit-Exec $idI 'probe.identity'
        Assert-That ($r.Status -in 200, 202) "submit -> $($r.Status)"
        $id = $r.Json.id
        $e = Wait-State $id @('Succeeded', 'Failed', 'TimedOut', 'Denied') 30
        Assert-That ($e.state -eq 'Succeeded') "state $($e.state)"
        $o = $e.stdoutTail | ConvertFrom-Json
        $w = (Invoke-Api GET "/workers/$idI").Json
        Assert-That ($o.ppid -eq $w.lastPid) "ppid $($o.ppid) != worker lastPid $($w.lastPid)"
        Assert-That ($o.ppid -ne $cpPid) "ppid trùng PID Control Plane $cpPid"
        Assert-That ($o.pid -eq $e.pid) "pid probe báo $($o.pid) != pid execution $($e.pid)"
        Start-Sleep -Milliseconds 500
        $cpLog = Read-Log $script:cp.Out; $wLog = Read-Log $script:wI.Err
        Assert-That ($cpLog.Contains($id)) 'log Control Plane không chứa execution id'
        Assert-That ($wLog.Contains($id)) 'log Worker không chứa execution id (job_id)'
        $script:ex.E3 = $id
        $script:e3 = "execution=$id ppid=$($o.ppid) worker.lastPid=$($w.lastPid) controlPlanePid=$cpPid probePid=$($o.pid) host=$($o.hostname)"
    }

    # ---------------------------------------------------------------- E4
    Test-Case 'E4' 'probe.exit code=3: Failed, exitCode 3, stderr chứa bye' {
        $r = Submit-Exec $idI 'probe.exit' @{ code = '3' }
        Assert-That ($r.Status -in 200, 202) "submit -> $($r.Status): $($r.Json.detail)"
        $e = Wait-State $r.Json.id @('Failed', 'Succeeded', 'TimedOut') 30
        Assert-That ($e.state -eq 'Failed') "state $($e.state)"
        Assert-That ($e.exitCode -eq 3) "exitCode $($e.exitCode)"
        Assert-That ($e.stderrTail -match 'bye') 'stderr không chứa bye'
        $script:ex.E4 = $r.Json.id
    }

    # ---------------------------------------------------------------- E5
    Test-Case 'E5' 'probe.sleep 60 timeout 3: TimedOut ≤ 6 s, PID không còn' {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $r = Submit-Exec $idI 'probe.sleep' @{ seconds = '60' } @{ timeoutSeconds = 3 }
        Assert-That ($r.Status -in 200, 202) "submit -> $($r.Status): $($r.Json.detail)"
        $e = Wait-State $r.Json.id @('TimedOut', 'Succeeded', 'Failed', 'Cancelled') 20
        $el = $sw.Elapsed.TotalSeconds
        Assert-That ($e.state -eq 'TimedOut') "state $($e.state)"
        Assert-That ($el -le 6) "mất $([math]::Round($el,1))s > 6s"
        $p = Get-Pid-Of $e
        Wait-Until { -not (Test-Alive $p) } 5 "PID $p chết" | Out-Null
        $script:ex.E5 = $r.Json.id
        $script:e5 = "execution=$($r.Json.id) elapsed=$([math]::Round($el,1))s pid=$p"
    }

    # ---------------------------------------------------------------- E6
    Test-Case 'E6' 'probe.sleep child=true → cancel: Cancelled, PID cha và con đều chết' {
        $r = Submit-Exec $idI 'probe.sleep' @{ seconds = '60'; child = 'true' }
        Assert-That ($r.Status -in 200, 202) "submit -> $($r.Status): $($r.Json.detail)"
        $id = $r.Json.id
        $e = Wait-Until { $x = Get-Exec $id; if ($x.state -eq 'Running' -and $x.stdoutTail -match 'child (\d+)') { $x } } 20 'Running và có dòng child <pid>'
        $parent = Get-Pid-Of $e; $child = [int]([regex]::Match($e.stdoutTail, 'child (\d+)').Groups[1].Value)
        Assert-That ((Test-Alive $parent) -and (Test-Alive $child)) 'cha/con phải còn sống trước khi cancel'
        $c = Invoke-Api POST "/executions/$id/cancel"
        Assert-That ($c.Status -lt 300) "cancel -> $($c.Status)"
        $f = Wait-State $id @('Cancelled', 'Succeeded', 'Failed', 'TimedOut') 20
        Assert-That ($f.state -eq 'Cancelled') "state $($f.state)"
        Wait-Until { -not (Test-Alive $parent) -and -not (Test-Alive $child) } 6 "PID $parent và $child chết" | Out-Null
        $script:ex.E6 = $id
        $script:e6 = "execution=$id parent=$parent child=$child"
    }

    # ---------------------------------------------------------------- E7
    Test-Case 'E7' 'probe.mark + dev redispatch khi Running: Worker báo duplicate, đúng 1 file .mark' {
        $dir = Join-Path $wdI 'work\mark'
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        $r = Submit-Exec $idI 'probe.mark' @{ dir = $dir }
        Assert-That ($r.Status -in 200, 202) "submit -> $($r.Status): $($r.Json.detail)"
        $id = $r.Json.id
        if ($r.Json.state -eq 'AwaitingApproval') {
            $a = Invoke-Api POST "/executions/$id/approve"
            Assert-That ($a.Status -lt 300) "approve -> $($a.Status)"
        }
        Wait-State $id @('Running') 20 | Out-Null
        $d = Invoke-Api POST "/dev/executions/$id/redispatch"
        Assert-That ($d.Status -lt 300) "redispatch -> $($d.Status)"
        $e = Wait-State $id @('Succeeded', 'Failed', 'TimedOut') 30
        Assert-That ($e.state -eq 'Succeeded') "state $($e.state)"
        $marks = @(Get-ChildItem $dir -Filter '*.mark' -ErrorAction SilentlyContinue)
        Assert-That ($marks.Count -eq 1) "kỳ vọng đúng 1 file .mark, có $($marks.Count)"
        Assert-That ((Read-Log $script:wI.Err) -match 'duplicate dispatch ignored') 'log Worker không có "duplicate dispatch ignored"'
        $script:ex.E7 = $id
        $script:e7 = "execution=$id markFiles=$($marks.Count) ($($marks[0].Name))"
    }

    # ---------------------------------------------------------------- E8
    Test-Case 'E8' 'Kill Control Plane khi đang chạy rồi khởi động lại: về Succeeded, tick 1..8 không trùng, history còn' {
        $r = Submit-Exec $idI 'probe.sleep' @{ seconds = '8' }
        Assert-That ($r.Status -in 200, 202) "submit -> $($r.Status): $($r.Json.detail)"
        $id = $r.Json.id
        Wait-State $id @('Running') 20 | Out-Null
        Start-Sleep -Seconds 2
        Stop-Tree $script:cp.P.Id
        $null = $script:cp.P.WaitForExit(10000)
        Start-ControlPlane
        $e = Wait-State $id @('Succeeded', 'Failed', 'ManualReview', 'TimedOut', 'Cancelled') 90
        Assert-That ($e.state -eq 'Succeeded') "state $($e.state) (reason: $($e.stateReason))"
        $ticks = @([regex]::Matches($e.stdoutTail, 'tick (\d+)') | ForEach-Object { [int]$_.Groups[1].Value })
        Assert-That (($ticks -join ',') -eq '1,2,3,4,5,6,7,8') "ticks: $($ticks -join ',')"
        foreach ($k in 'E3', 'E4', 'E5', 'E6', 'E7') {
            Assert-That ($null -ne (Invoke-Api GET "/executions/$($script:ex[$k])").Json.id) "execution $k biến mất sau restart"
        }
        $script:ex.E8 = $id
        $script:e8 = "execution=$id ticks=$($ticks -join ',')"
    }

    # ---------------------------------------------------------------- E9
    Test-Case 'E9' 'Kill Worker khi đang chạy: ReconciliationRequired → chạy lại Worker → ManualReview, không chạy lại' {
        Wait-Online $idB | Out-Null
        $r = Submit-Exec $idB 'probe.sleep' @{ seconds = '30' }
        Assert-That ($r.Status -in 200, 202) "submit -> $($r.Status): $($r.Json.detail)"
        $id = $r.Json.id
        $e = Wait-State $id @('Running') 20
        $probePid = Get-Pid-Of $e
        $before = @((Invoke-Api GET '/executions?limit=200').Json).Count
        # Chỉ kill process Worker (không /T): kill cả cây làm probe chết trước, Worker kịp ghi Failed thật vào journal
        # và đó là kết quả trung thực khác, không phải kịch bản "Worker chết giữa chừng".
        Stop-Process -Id $script:wB.P.Id -Force
        Wait-State $id @('ReconciliationRequired') 40 | Out-Null
        $script:wB = Start-Worker $wdB 'worker-background-2'
        $f = Wait-State $id @('ManualReview', 'Succeeded', 'Failed') 60
        Assert-That ($f.state -eq 'ManualReview') "state $($f.state)"
        Wait-Until { -not (Test-Alive $probePid) } 10 "probe PID $probePid chết" | Out-Null
        $after = @((Invoke-Api GET '/executions?limit=200').Json).Count
        Assert-That ($after -eq $before) "có execution mới sau reconcile ($before → $after)"
        $script:ex.E9 = $id
        $script:e9 = "execution=$id probePid=$probePid state=$($f.state) reason=$($f.stateReason)"
    }

    # ---------------------------------------------------------------- E10
    Test-Case 'E10' 'Âm tính: 401, agent approve 403, agent Modify Denied, @2 bị chặn, Expired, revoke → exit 4, protocol 99 → exit 3' {
        $n = Invoke-Api GET '/workers' $null ''
        Assert-That ($n.Status -eq 401) "không key -> $($n.Status)"

        $s = Submit-Exec $idI 'probe.sleep' @{ seconds = '5' } @{} $script:AgentKey
        Assert-That ($s.Status -eq 202 -and $s.Json.state -eq 'AwaitingApproval') "agent probe.sleep -> $($s.Status) $($s.Json.state)"
        $ap = Invoke-Api POST "/executions/$($s.Json.id)/approve" $null $script:AgentKey
        Assert-That ($ap.Status -eq 403) "agent approve -> $($ap.Status)"
        $null = Invoke-Api POST "/executions/$($s.Json.id)/deny"

        $m = Submit-Exec $idI 'probe.mark' @{ dir = (Join-Path $wdI 'work\mark') } @{} $script:AgentKey
        Assert-That ($m.Status -eq 403) "agent probe.mark -> $($m.Status)"
        Assert-That ((Get-Exec $m.Json.executionId).state -eq 'Denied') 'agent probe.mark phải ở state Denied'

        $v = Invoke-Api POST '/executions' @{ workerId = $idI; actionId = 'probe.identity'; actionVersion = 2; params = @{} }
        Assert-That ($v.Status -in 400, 404, 409) "probe.identity@2 -> $($v.Status)"
        $script:e10v = $v.Status

        # Expired: dừng Worker background rồi gửi request hết hạn sau 2 s.
        Stop-Tree $script:wB.P.Id
        $x = Submit-Exec $idB 'probe.identity' @{} @{ expiresInSeconds = 2 }
        Assert-That ($x.Status -in 200, 202) "submit khi worker offline -> $($x.Status): $($x.Json.detail)"
        Wait-State $x.Json.id @('Expired', 'Succeeded') 15 | Out-Null
        Assert-That ((Get-Exec $x.Json.id).state -eq 'Expired') 'state phải là Expired'

        # Revoke: Worker chạy lại rồi bị revoke thì exit 4.
        $script:wB = Start-Worker $wdB 'worker-background-3'
        Wait-Online $idB | Out-Null
        $rv = Invoke-Api POST "/workers/$idB/revoke"
        Assert-That ($rv.Status -lt 300) "revoke -> $($rv.Status)"
        Assert-That ($script:wB.P.WaitForExit(20000)) 'Worker bị revoke vẫn chạy sau 20 s'
        Assert-That ($script:wB.P.ExitCode -eq 4) "Worker bị revoke exit $($script:wB.P.ExitCode), kỳ vọng 4"

        # --protocol-major 99: dùng bản sao identity để không đụng session đang chạy.
        $wdP = Join-Path $work 'worker-proto'
        New-Item -ItemType Directory -Force -Path $wdP | Out-Null
        Copy-Item (Join-Path $wdI '*') $wdP -Recurse -Force -Exclude 'work', 'journal.jsonl'
        $pp = Start-Worker $wdP 'worker-proto99' @('--protocol-major', '99')
        Assert-That ($pp.P.WaitForExit(20000)) '--protocol-major 99 không thoát'
        Assert-That ($pp.P.ExitCode -eq 3) "--protocol-major 99 exit $($pp.P.ExitCode), kỳ vọng 3"
    }

    # ---------------------------------------------------------------- E11
    Test-Case 'E11' 'Đo RSS idle của Control Plane và Worker sau 10 s (baseline, không ngưỡng)' {
        Start-Sleep -Seconds 10
        $cpMb = [math]::Round((Get-Process -Id $script:cp.P.Id).WorkingSet64 / 1MB, 1)
        $wMb = [math]::Round((Get-Process -Id $script:wI.P.Id).WorkingSet64 / 1MB, 1)
        $script:e11 = "controlPlaneRssMB=$cpMb workerInteractiveRssMB=$wMb (idle 10 s, Debug build)"
        Write-Host "     $($script:e11)"
    }
    $exitCode = 0
}
catch {
    Write-Host "E2E aborted: $($_.Exception.Message)" -ForegroundColor Red
    $script:notes.Add("ABORTED: $($_.Exception.Message)")
}
finally {
    foreach ($p in $script:procs) { if ($p -and -not $p.HasExited) { Stop-Tree $p.Id } }
    $fail = @($script:results | Where-Object { -not $_.Ok })
    $md = [System.Collections.Generic.List[string]]::new()
    $md.Add("# E2E evidence $ts"); $md.Add('')
    $md.Add("- Máy: $env:COMPUTERNAME, $([Environment]::OSVersion.VersionString); PowerShell $($PSVersionTable.PSVersion)")
    $md.Add("- Control Plane $api (gRPC $grpc), DataDir $cpDir (DevTools bật). Worker là process riêng, danh tính và data dir riêng, kết nối qua socket loopback.")
    $md.Add('- **A-07 chỉ đạt mức local-equivalent**: chưa có Machine B nên chưa chứng minh G1 hai máy.'); $md.Add('')
    $md.Add('| ID | Kịch bản | Kết quả | Thời gian | Ghi chú |'); $md.Add('|---|---|---|---|---|')
    foreach ($r in $script:results) { $md.Add("| $($r.Id) | $($r.Title) | $(if ($r.Ok) { 'PASS' } else { 'FAIL' }) | $($r.Sec)s | $($r.Why) |") }
    $md.Add(''); $md.Add('## Số liệu')
    foreach ($k in 'e3', 'e5', 'e6', 'e7', 'e8', 'e9', 'e11') { $v = Get-Variable -Scope Script -Name $k -ValueOnly -ErrorAction SilentlyContinue; if ($v) { $md.Add("- ${k}: $v") } }
    if ($script:rejectExit -ne $null) { $md.Add("- e1: worker bị reject exit $($script:rejectExit)") }
    if ($script:e10v) { $md.Add("- e10: probe.identity@2 -> HTTP $($script:e10v)") }
    foreach ($n in $script:notes) { $md.Add("- $n") }
    $md.Add(''); $md.Add("Log đầy đủ: ``$logs``")
    # Trích log (không chứa credential: Worker không log credential, Control Plane chỉ log 8 ký tự hash).
    foreach ($f in Get-ChildItem $logs -Filter '*.log' -ErrorAction SilentlyContinue | Where-Object { $_.Name -match 'controlplane\.out|worker-interactive\.err' }) {
        $md.Add(''); $md.Add("## $($f.Name) (30 dòng cuối)"); $md.Add('```')
        (Read-Log $f.FullName) -split "`r?`n" | Select-Object -Last 30 | ForEach-Object { $md.Add($_) }
        $md.Add('```')
    }
    Set-Content -Path (Join-Path $art 'evidence.md') -Value $md -Encoding utf8
    Write-Host ''
    Write-Host "E2E: $(@($script:results | Where-Object Ok).Count)/$($script:results.Count) PASS. Evidence: $(Join-Path $art 'evidence.md')"
    if ($fail.Count -gt 0 -or $exitCode -ne 0 -or $script:results.Count -ne 11) { $exitCode = 1 }
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
exit $exitCode
