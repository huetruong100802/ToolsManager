# E2E của ToolBox Platform: G1 (plan-platform-g1 §8, E1-E11) và G3 workflow (plan-platform-g3 §7, E12-E18).
# Process thật, DataDir tạm, Control Plane bật DevTools.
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

# PowerShell 7 trả body application/problem+json dưới dạng byte[], không phải chuỗi: giải mã UTF-8 trước khi parse.
function ConvertFrom-Body($Response) {
    $text = if ($Response.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($Response.Content) } else { [string]$Response.Content }
    if (-not $text) { return $null }
    try { $text | ConvertFrom-Json -Depth 20 } catch { $null }
}

function Invoke-Api([string]$Method, [string]$Path, $Body = $null, [string]$Key = $script:UserKey) {
    $h = @{}
    if ($Key) { $h['X-Api-Key'] = $Key }
    $args2 = @{ Uri = "$api/api/v1$Path"; Method = $Method; Headers = $h; SkipHttpErrorCheck = $true; TimeoutSec = 20 }
    if ($null -ne $Body) { $args2.Body = ($Body | ConvertTo-Json -Depth 6 -Compress); $args2.ContentType = 'application/json' }
    $r = Invoke-WebRequest @args2
    $json = $null
    $json = ConvertFrom-Body $r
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
    $w = Start-Proc $workerExe @('enroll', '--server', $grpc, "--token=$tok", '--context', $Context, '--data-dir', $DataDir, '--wait-seconds', '90') "enroll-$Context"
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

# ---- G3: workflow ----
$tbx = Join-Path $platformRoot 'src\ToolBox.Cli\bin\Debug\net10.0\tbx.exe'

# Biến PowerShell không phân biệt hoa thường: đừng đặt tên biến cục bộ là $json ở đây, nó sẽ ghi vào tham số [string]$Body.
function Invoke-ApiRaw([string]$Method, [string]$Path, [string]$Body, [string]$Key = $script:UserKey) {
    $r = Invoke-WebRequest -Uri "$api/api/v1$Path" -Method $Method -Headers @{ 'X-Api-Key' = $Key } -Body $Body `
        -ContentType 'application/json' -SkipHttpErrorCheck -TimeoutSec 20
    [pscustomobject]@{ Status = [int]$r.StatusCode; Json = (ConvertFrom-Body $r) }
}

function New-Wf([string]$Id, [string]$Steps, [string]$Inputs = '{}') {
    '{"apiVersion":"toolbox.io/workflow/v1","kind":"Workflow","metadata":{"id":"' + $Id + '"},"spec":{"inputs":' + $Inputs + ',"steps":' + $Steps + '}}'
}

function Publish-Wf([string]$Json) {
    $r = Invoke-ApiRaw POST '/workflows' $Json
    Assert-That ($r.Status -eq 201) "publish -> $($r.Status): $($r.Json.detail) $(@($r.Json.errors | ForEach-Object { $_.message }) -join '; ')"
    $r.Json
}

function Start-Run([string]$Workflow, [hashtable]$Inputs = @{}, [string]$Key = $script:UserKey) {
    $r = Invoke-Api POST '/runs' @{ workflowId = $Workflow; inputs = $Inputs } $Key
    Assert-That ($r.Status -eq 202) "start run $Workflow -> $($r.Status): $($r.Json.detail)"
    $r.Json.id
}

function Get-Run([string]$Id) {
    $r = Invoke-Api GET "/runs/$Id"
    Assert-That ($r.Status -eq 200) "GET run $Id -> $($r.Status)"
    $r.Json
}

function Get-Step($Run, [string]$StepId) { $Run.steps | Where-Object { $_.id -eq $StepId } | Select-Object -First 1 }

$runTerminal = @('Succeeded', 'Failed', 'Cancelled', 'NeedsAttention')
function Wait-Run([string]$Id, [double]$Seconds = 60) {
    Wait-Until { $r = Get-Run $Id; if ($runTerminal -contains $r.state) { $r } } $Seconds "run $Id to finish"
}

# Tên tham số khác $Cond của Wait-Until: scriptblock chạy trong scope của Wait-Until nên trùng tên sẽ đệ quy vô hạn.
function Wait-Step([string]$RunId, [string]$StepId, [scriptblock]$StepCond, [double]$Seconds, [string]$What) {
    Wait-Until { $s = Get-Step (Get-Run $RunId) $StepId; if ($s -and (& $StepCond $s)) { $s } } $Seconds "step $StepId $What"
}

function Get-ParentPid([int]$ProcId) { [int](Get-CimInstance Win32_Process -Filter "ProcessId = $ProcId").ParentProcessId }

function Get-RunExecutions([string]$RunId) {
    @((Invoke-Api GET '/executions?limit=200').Json | Where-Object { $_.idempotencyKey -like "wf:${RunId}:*" })
}

$exitCode = 1
try {
    Write-Host "== E2E $ts | work=$work | api=$api grpc=$grpc"
    if (-not $SkipBuild) {
        Write-Host 'Build control plane + worker...'
        & dotnet build $cpProj -c Debug --nologo -v q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'dotnet build ControlPlane failed' }
        & dotnet build (Join-Path $platformRoot 'src\ToolBox.Cli\ToolBox.Cli.csproj') -c Debug --nologo -v q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'dotnet build Cli failed' }
        & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'cargo.ps1') build --workspace | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'cargo build failed' }
    }
    foreach ($f in @($workerExe, (Join-Path $wBin 'toolbox-probe.exe'), $tbx)) { if (-not (Test-Path $f)) { throw "missing $f" } }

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
        # Dashboard phải được phục vụ cả khi chạy DLL của bản build (không publish), như dev-up.ps1 làm.
        foreach ($u in '/', '/app.js') {
            $s = (Invoke-WebRequest "$api$u" -SkipHttpErrorCheck -TimeoutSec 10).StatusCode
            Assert-That ($s -eq 200) "dashboard $u -> HTTP $s"
        }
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

    # ================================================================ G3: workflow (plan-platform-g3 §7, E12-E18)
    # Sau E10 Worker background cũ đã bị revoke. Dừng Worker interactive cũ và enroll một cặp mới,
    # để mỗi context có đúng một Worker online và bằng chứng không bị lẫn.
    Stop-Tree $script:wI.P.Id
    $wdI3 = Join-Path $work 'worker-g3-interactive'; $wdB3 = Join-Path $work 'worker-g3-background'
    foreach ($pair in @(@($wdI3, 'interactive'), @($wdB3, 'background'))) {
        $en = Enroll-Worker $pair[0] $pair[1] $true
        if ($en.Exit -ne 0) { throw "G3 enroll $($pair[1]) exit $($en.Exit)" }
    }
    $idI3 = ((Get-Content (Join-Path $wdI3 'identity.json') -Raw) | ConvertFrom-Json).workerId
    $idB3 = ((Get-Content (Join-Path $wdB3 'identity.json') -Raw) | ConvertFrom-Json).workerId
    $script:wI3 = Start-Worker $wdI3 'worker-g3-interactive'
    $script:wB3 = Start-Worker $wdB3 'worker-g3-background'
    Wait-Online $idI3 | Out-Null; Wait-Online $idB3 | Out-Null
    $env:TOOLBOX_API = $api; $env:TOOLBOX_KEY = $script:UserKey

    # ---------------------------------------------------------------- E12
    Test-Case 'E12' 'Workflow diamond qua 2 Worker: b và c song song trên 2 Worker khác nhau, d chạy sau cả hai' {
        Publish-Wf (Get-Content (Join-Path $platformRoot 'contracts\workflows\diamond-demo.json') -Raw) | Out-Null
        $run = Start-Run 'diamond-demo' @{ code = '0' }
        $both = Wait-Until {
            $r = Get-Run $run; $b = Get-Step $r 'b'; $c = Get-Step $r 'c'
            if ($b.execution.state -eq 'Running' -and $c.execution.state -eq 'Running' -and $b.execution.pid -and $c.execution.pid) { $r }
        } 30 'b và c cùng Running'
        $b = Get-Step $both 'b'; $c = Get-Step $both 'c'
        Assert-That ($b.execution.workerId -eq $idB3) "b chạy trên $($b.execution.workerId), kỳ vọng Worker background $idB3"
        Assert-That ($c.execution.workerId -eq $idI3) "c chạy trên $($c.execution.workerId), kỳ vọng Worker interactive $idI3"
        $pb = Get-ParentPid $b.execution.pid; $pc = Get-ParentPid $c.execution.pid
        $lb = (Invoke-Api GET "/workers/$idB3").Json.lastPid; $lc = (Invoke-Api GET "/workers/$idI3").Json.lastPid
        Assert-That ($pb -eq $lb) "parent của b ($pb) != PID Worker background ($lb)"
        Assert-That ($pc -eq $lc) "parent của c ($pc) != PID Worker interactive ($lc)"
        Assert-That ($lb -ne $lc -and $pb -ne $script:cp.P.Id) 'hai Worker trùng PID hoặc process chạy dưới Control Plane'

        $f = Wait-Run $run 60
        Assert-That ($f.state -eq 'Succeeded') "run $($f.state): $($f.stateReason)"
        $a = (Get-Step $f 'a').execution; $b = (Get-Step $f 'b').execution; $c = (Get-Step $f 'c').execution; $d = (Get-Step $f 'd').execution
        Assert-That ($b.startedAt -ge $a.endedAt -and $c.startedAt -ge $a.endedAt) 'b hoặc c bắt đầu trước khi a xong'
        Assert-That ($d.startedAt -ge [math]::Max($b.endedAt, $c.endedAt)) 'd bắt đầu trước khi b và c cùng xong'
        Assert-That ($b.startedAt -lt $c.endedAt -and $c.startedAt -lt $b.endedAt) 'b và c không chồng thời gian'
        $n = (Get-RunExecutions $run).Count
        Assert-That ($n -eq 4) "kỳ vọng 4 execution cho 4 bước, có $n"
        $script:e12 = "run=$run b=$($b.id)@background parent=$pb c=$($c.id)@interactive parent=$pc overlap=$([math]::Min($b.endedAt,$c.endedAt) - [math]::Max($b.startedAt,$c.startedAt))ms d.start-max(b,c).end=$($d.startedAt - [math]::Max($b.endedAt,$c.endedAt))ms executions=$n"
    }

    # ---------------------------------------------------------------- E13
    Test-Case 'E13' 'Bước exit 3: bước phụ thuộc Skipped, nhánh độc lập Succeeded, run Failed, tbx wf run --wait exit 1' {
        Publish-Wf (New-Wf 'branchy' ('[{"id":"fail","action":"probe.exit","actionVersion":1,"inputs":{"code":"3"}},' +
            '{"id":"after","action":"probe.identity","actionVersion":1,"dependsOn":["fail"]},' +
            '{"id":"other","action":"probe.identity","actionVersion":1}]')) | Out-Null
        $out = (& $tbx wf run branchy --wait 2>&1 | Out-String)
        $code = $LASTEXITCODE
        Assert-That ($code -eq 1) "tbx wf run --wait exit $code, kỳ vọng 1. Output: $out"
        Assert-That ($out -match 'run Failed') "output không có 'run Failed': $out"
        $runId = [regex]::Match($out, 'run (r-[0-9a-f]+)').Groups[1].Value
        $r = Get-Run $runId
        $fail = Get-Step $r 'fail'; $after = Get-Step $r 'after'; $other = Get-Step $r 'other'
        Assert-That ($fail.state -eq 'Failed' -and $fail.execution.exitCode -eq 3) "fail: $($fail.state) exit $($fail.execution.exitCode)"
        Assert-That ($after.state -eq 'Skipped' -and $null -eq $after.execution) "after: $($after.state)"
        Assert-That ($other.state -eq 'Succeeded') "other: $($other.state)"
        $script:e13 = "run=$runId tbxExit=$code fail=exit $($fail.execution.exitCode) after=$($after.state) other=$($other.state)"
    }

    # ---------------------------------------------------------------- E14
    Test-Case 'E14' 'Định nghĩa lỗi (chu trình, thiếu phụ thuộc, trùng id, action lạ): 400 kèm lỗi, không lưu; tbx validate exit 1' {
        $before = @((Invoke-Api GET '/workflows').Json).Count
        $cases = [ordered]@{
            cycle              = '[{"id":"c","action":"probe.identity","actionVersion":1,"dependsOn":["d"]},{"id":"d","action":"probe.identity","actionVersion":1,"dependsOn":["c"]}]'
            unknown_dependency = '[{"id":"a","action":"probe.identity","actionVersion":1,"dependsOn":["z"]}]'
            duplicate_step     = '[{"id":"a","action":"probe.identity","actionVersion":1},{"id":"a","action":"probe.identity","actionVersion":1}]'
            unknown_action     = '[{"id":"a","action":"probe.nope","actionVersion":1}]'
        }
        $seen = @()
        foreach ($k in $cases.Keys) {
            $r = Invoke-ApiRaw POST '/workflows' (New-Wf ('bad-' + ($k -replace '_', '-')) $cases[$k])
            Assert-That ($r.Status -eq 400) "$k -> HTTP $($r.Status)"
            $codes = @($r.Json.errors | ForEach-Object { $_.code })
            Assert-That ($codes -contains $k) "${k}: lỗi trả về $($codes -join ',')"
            $seen += "$k=$($r.Json.errors[0].message)"
        }
        $after = @((Invoke-Api GET '/workflows').Json).Count
        Assert-That ($after -eq $before) "số workflow đổi từ $before thành $after"
        $tmp = Join-Path $work 'bad-cycle.json'
        Set-Content -Path $tmp -Value (New-Wf 'bad-cycle' $cases.cycle) -Encoding utf8
        $vout = (& $tbx wf validate $tmp 2>&1 | Out-String)
        Assert-That ($LASTEXITCODE -eq 1) "tbx wf validate exit $LASTEXITCODE. Output: $vout"
        $script:e14 = ($seen -join ' | ')
    }

    # ---------------------------------------------------------------- E15
    Test-Case 'E15' 'Bước cần duyệt chờ Human, agent không approve được; run của agent có bước Modify bị Denied; agent không publish được' {
        $dir = Join-Path $wdI3 'work\mark-g3'
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        Publish-Wf (New-Wf 'needs-approval' ('[{"id":"mark","action":"probe.mark","actionVersion":1,"inputs":{"dir":"${inputs.dir}"},"worker":{"context":"interactive"}},' +
            '{"id":"next","action":"probe.identity","actionVersion":1,"dependsOn":["mark"]}]') '{"dir":{"type":"path"}}') | Out-Null
        $run = Start-Run 'needs-approval' @{ dir = $dir }
        $m = Wait-Step $run 'mark' { param($s) $s.execution.state -eq 'AwaitingApproval' } 20 'chờ duyệt'
        Start-Sleep -Seconds 2
        $r = Get-Run $run
        Assert-That ($r.state -eq 'Running' -and (Get-Step $r 'next').state -eq 'Waiting') "trong lúc chờ duyệt: run $($r.state), next $((Get-Step $r 'next').state)"
        Assert-That (@(Get-ChildItem $dir -Filter '*.mark').Count -eq 0) 'đã có file .mark trước khi duyệt'
        $ag = Invoke-Api POST "/executions/$($m.execution.id)/approve" $null $script:AgentKey
        Assert-That ($ag.Status -eq 403) "agent approve -> $($ag.Status)"
        $hu = Invoke-Api POST "/executions/$($m.execution.id)/approve"
        Assert-That ($hu.Status -eq 200) "human approve -> $($hu.Status)"
        $f = Wait-Run $run 30
        Assert-That ($f.state -eq 'Succeeded') "run $($f.state): $($f.stateReason)"
        $marks = @(Get-ChildItem $dir -Filter '*.mark').Count
        Assert-That ($marks -eq 1) "kỳ vọng 1 file .mark, có $marks"
        Assert-That ((Get-Exec $m.execution.id).approvedBy -eq 'local-user') 'approvedBy không phải local-user'

        Publish-Wf (New-Wf 'agent-modify' ('[{"id":"read","action":"probe.identity","actionVersion":1},' +
            '{"id":"modify","action":"probe.mark","actionVersion":1,"dependsOn":["read"],"inputs":{"dir":"${inputs.dir}"}}]') '{"dir":{"type":"path"}}') | Out-Null
        $ar = Start-Run 'agent-modify' @{ dir = $dir } $script:AgentKey
        $af = Wait-Run $ar 30
        $mod = Get-Step $af 'modify'
        Assert-That ($af.state -eq 'Failed' -and $mod.execution.state -eq 'Denied') "run agent: $($af.state), modify $($mod.execution.state)"
        Assert-That ((Get-Step $af 'read').state -eq 'Succeeded') 'bước Read của agent phải Succeeded'
        $pub = Invoke-ApiRaw POST '/workflows' (New-Wf 'agent-wf' '[{"id":"a","action":"probe.identity","actionVersion":1}]') $script:AgentKey
        Assert-That ($pub.Status -eq 403) "agent publish -> $($pub.Status)"
        $script:e15 = "run=$run markExecution=$($m.execution.id) agentApprove=403 marks=$marks agentRun=$ar modify=$($mod.execution.state)"
    }

    # ---------------------------------------------------------------- E16
    Test-Case 'E16' 'Kill Worker khi bước chạy → NeedsAttention, không chạy lại; restart Control Plane giữa run → chạy tiếp, không trùng execution' {
        Publish-Wf (New-Wf 'lost-demo' ('[{"id":"long","action":"probe.sleep","actionVersion":1,"inputs":{"seconds":"30"},"worker":{"context":"background"}},' +
            '{"id":"after","action":"probe.identity","actionVersion":1,"dependsOn":["long"]},' +
            '{"id":"side","action":"probe.identity","actionVersion":1,"worker":{"context":"interactive"}}]')) | Out-Null
        $run = Start-Run 'lost-demo'
        $s = Wait-Step $run 'long' { param($s) $s.execution.state -eq 'Running' -and $s.execution.pid } 30 'Running'
        $probePid = [int]$s.execution.pid
        Stop-Process -Id $script:wB3.P.Id -Force    # chỉ Worker, không cả cây (xem E9)
        Wait-State $s.execution.id @('ReconciliationRequired') 40 | Out-Null
        $script:wB3 = Start-Worker $wdB3 'worker-g3-background-2'
        $f = Wait-Run $run 60
        Assert-That ($f.state -eq 'NeedsAttention') "run $($f.state): $($f.stateReason)"
        $long = Get-Step $f 'long'
        Assert-That ($long.state -eq 'NeedsAttention' -and $long.execution.state -eq 'ManualReview') "long: $($long.state) / $($long.execution.state)"
        Assert-That ((Get-Step $f 'after').state -eq 'Skipped') "after: $((Get-Step $f 'after').state)"
        Assert-That ((Get-Step $f 'side').state -eq 'Succeeded') "side: $((Get-Step $f 'side').state)"
        Assert-That (@($long.attempts).Count -eq 1) "long có $(@($long.attempts).Count) lần thử"
        Wait-Until { -not (Test-Alive $probePid) } 10 "probe PID $probePid chết" | Out-Null
        Start-Sleep -Seconds 2
        $n1 = (Get-RunExecutions $run).Count
        Assert-That ($n1 -eq 2) "lost-demo: kỳ vọng 2 execution (long, side), có $n1"

        Wait-Online $idB3 | Out-Null
        Publish-Wf (New-Wf 'restart-demo' ('[{"id":"s1","action":"probe.sleep","actionVersion":1,"inputs":{"seconds":"6"},"worker":{"context":"interactive"}},' +
            '{"id":"s2","action":"probe.identity","actionVersion":1,"dependsOn":["s1"]}]')) | Out-Null
        $run2 = Start-Run 'restart-demo'
        $s1 = Wait-Step $run2 's1' { param($s) $s.execution.state -eq 'Running' } 30 'Running'
        Start-Sleep -Seconds 1
        Stop-Tree $script:cp.P.Id
        $null = $script:cp.P.WaitForExit(10000)
        Start-ControlPlane
        $f2 = Wait-Run $run2 90
        Assert-That ($f2.state -eq 'Succeeded') "restart-demo: $($f2.state): $($f2.stateReason)"
        Assert-That ((Get-Step $f2 's1').execution.id -eq $s1.execution.id) 's1 đổi execution sau restart'
        $ticks = @([regex]::Matches((Get-Exec $s1.execution.id).stdoutTail, 'tick (\d+)') | ForEach-Object { [int]$_.Groups[1].Value })
        Assert-That (($ticks -join ',') -eq '1,2,3,4,5,6') "ticks: $($ticks -join ',')"
        $n2 = (Get-RunExecutions $run2).Count
        Assert-That ($n2 -eq 2) "restart-demo: kỳ vọng 2 execution, có $n2"
        $script:e16 = "lost: run=$run long=$($long.execution.id) ManualReview executions=$n1 | restart: run=$run2 s1=$($s1.execution.id) ticks=$($ticks -join ',') executions=$n2"
    }

    # ---------------------------------------------------------------- E17
    Test-Case 'E17' 'Cancel run khi 2 bước đang chạy: process (cả process con) chết, bước chưa chạy Cancelled, run Cancelled' {
        Wait-Online $idB3 | Out-Null; Wait-Online $idI3 | Out-Null
        Publish-Wf (New-Wf 'cancel-demo' ('[{"id":"b","action":"probe.sleep","actionVersion":1,"inputs":{"seconds":"30","child":"true"},"worker":{"context":"background"}},' +
            '{"id":"c","action":"probe.sleep","actionVersion":1,"inputs":{"seconds":"30"},"worker":{"context":"interactive"}},' +
            '{"id":"d","action":"probe.identity","actionVersion":1,"dependsOn":["b","c"]}]')) | Out-Null
        $run = Start-Run 'cancel-demo'
        $r = Wait-Until {
            $x = Get-Run $run; $b = Get-Step $x 'b'; $c = Get-Step $x 'c'
            if ($b.execution.state -eq 'Running' -and $c.execution.state -eq 'Running' -and (Get-Exec $b.execution.id).stdoutTail -match 'child (\d+)') { $x }
        } 30 'b, c Running và b đã in child <pid>'
        $bExec = (Get-Step $r 'b').execution; $cExec = (Get-Step $r 'c').execution
        $bPid = [int]$bExec.pid; $cPid = [int]$cExec.pid
        $child = [int]([regex]::Match((Get-Exec $bExec.id).stdoutTail, 'child (\d+)').Groups[1].Value)
        $cr = Invoke-Api POST "/runs/$run/cancel"
        Assert-That ($cr.Status -eq 202) "cancel run -> $($cr.Status)"
        $f = Wait-Run $run 30
        Assert-That ($f.state -eq 'Cancelled') "run $($f.state): $($f.stateReason)"
        foreach ($id in 'b', 'c') {
            $st = Get-Step $f $id
            Assert-That ($st.state -eq 'Cancelled' -and $st.execution.state -eq 'Cancelled') "${id}: $($st.state) / $($st.execution.state)"
        }
        $d = Get-Step $f 'd'
        Assert-That ($d.state -eq 'Cancelled' -and $null -eq $d.execution) "d: $($d.state), execution $($d.execution.id)"
        Wait-Until { -not (Test-Alive $bPid) -and -not (Test-Alive $cPid) -and -not (Test-Alive $child) } 10 "PID $bPid, $cPid, $child chết" | Out-Null
        $script:e17 = "run=$run b=$bPid(child $child) c=$cPid all dead; d=Cancelled without execution"
    }

    # ---------------------------------------------------------------- E18
    Test-Case 'E18' 'Bước ghim vào Worker đã revoke: Failed NoEligibleWorker, lý do "revoked", không có execution' {
        Publish-Wf (New-Wf 'pinned-revoked' ('[{"id":"p","action":"probe.identity","actionVersion":1,"worker":{"workerId":"' + $idB + '"},"scheduleTimeoutSeconds":2}]')) | Out-Null
        $run = Start-Run 'pinned-revoked'
        $f = Wait-Run $run 30
        $p = Get-Step $f 'p'
        Assert-That ($f.state -eq 'Failed' -and $p.state -eq 'Failed') "run $($f.state), p $($p.state)"
        Assert-That ($p.stateReason -match '^NoEligibleWorker') "reason: $($p.stateReason)"
        $cand = @($p.attempts)[0].selection.candidates
        Assert-That (@($cand).Count -eq 1 -and $cand[0].reason -eq 'revoked') "candidates: $(($cand | ForEach-Object { "$($_.workerId)=$($_.reason)" }) -join ', ')"
        Assert-That ($null -eq $p.execution -and (Get-RunExecutions $run).Count -eq 0) 'không được tạo execution'
        $script:e18 = "run=$run reason=$($p.stateReason)"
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
    $md.Add('- **A-07 chỉ đạt mức local-equivalent**: chưa có Machine B nên chưa chứng minh G1 hai máy.')
    $md.Add('- **A-14 (G3) chỉ đạt mức local-equivalent**: "hai Worker" là hai context (interactive, background) trên cùng một máy.'); $md.Add('')
    $md.Add('| ID | Kịch bản | Kết quả | Thời gian | Ghi chú |'); $md.Add('|---|---|---|---|---|')
    foreach ($r in $script:results) { $md.Add("| $($r.Id) | $($r.Title) | $(if ($r.Ok) { 'PASS' } else { 'FAIL' }) | $($r.Sec)s | $($r.Why) |") }
    $md.Add(''); $md.Add('## Số liệu')
    foreach ($k in 'e3', 'e5', 'e6', 'e7', 'e8', 'e9', 'e11', 'e12', 'e13', 'e14', 'e15', 'e16', 'e17', 'e18') { $v = Get-Variable -Scope Script -Name $k -ValueOnly -ErrorAction SilentlyContinue; if ($v) { $md.Add("- ${k}: $v") } }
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
    if ($fail.Count -gt 0 -or $exitCode -ne 0 -or $script:results.Count -ne 18) { $exitCode = 1 }
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
exit $exitCode
