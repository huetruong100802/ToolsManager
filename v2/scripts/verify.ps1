<#
.SYNOPSIS
  Cổng kiểm của Toolbox v2 (docs/plan-v2.md §7): build, test, publish NativeAOT, kiểm chức năng dưới AOT, đo ngưỡng ADR-014 D7.
  Máy dev và CI chạy cùng script này.

.PARAMETER Rid
  Runtime identifier để publish (mặc định theo hệ điều hành: win-x64 hoặc linux-x64).
.PARAMETER SkipTests
  Bỏ qua dotnet test (khi chỉ cần đo lại).
.PARAMETER Runs
  Số lần đo khởi động (mặc định 3; lần đầu là khởi động lạnh).

.OUTPUTS
  v2/artifacts/<rid>/app            bản publish của Toolbox
  v2/artifacts/<rid>/measure.json   số đo
  v2/artifacts/<rid>/measure.md     bảng số đo + so ngưỡng
  Mã thoát khác 0 khi một kiểm tra chức năng hỏng. Vượt ngưỡng hiệu năng chỉ báo, không làm hỏng (quyết định cổng P0 là của người).
#>
param(
    [string]$Rid = $(if ($IsWindows) { 'win-x64' } else { 'linux-x64' }),
    [switch]$SkipTests,
    [int]$Runs = 3
)

$ErrorActionPreference = 'Stop'
$env:AVALONIA_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

$v2 = Split-Path -Parent $PSScriptRoot
$out = Join-Path $v2 "artifacts/$Rid"
$appDir = Join-Path $out 'app'
$probeDir = Join-Path $out 'probe'
$exeName = if ($IsWindows) { 'Toolbox.exe' } else { 'Toolbox' }
$probeName = if ($IsWindows) { 'Toolbox.AotProbe.exe' } else { 'Toolbox.AotProbe' }
$failures = [System.Collections.Generic.List[string]]::new()

function Step([string]$name) { Write-Host "`n=== $name ===" -ForegroundColor Cyan }

# Chạy một exe, chờ xong, lấy stdout. Dùng Start-Process vì Toolbox.exe là WinExe: PowerShell không tự chờ app GUI.
function Invoke-Exe([string]$file, [string[]]$arguments, [hashtable]$envVars = @{}, [int]$timeoutSec = 180) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new($file)
    foreach ($a in $arguments) { $psi.ArgumentList.Add($a) }
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.UseShellExecute = $false
    foreach ($k in $envVars.Keys) { $psi.Environment[$k] = $envVars[$k] }
    $p = [System.Diagnostics.Process]::Start($psi)
    $stdout = $p.StandardOutput.ReadToEndAsync()
    $stderr = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit($timeoutSec * 1000)) { $p.Kill($true); throw "$file quá hạn $timeoutSec giây" }
    [pscustomobject]@{ Code = $p.ExitCode; Out = $stdout.Result; Err = $stderr.Result }
}

function Check([string]$name, [bool]$ok, [string]$detail) {
    if ($ok) { Write-Host "  ĐẠT  $name  $detail" -ForegroundColor Green }
    else { Write-Host "  HỎNG $name  $detail" -ForegroundColor Red; $failures.Add($name) }
}

Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $out | Out-Null

if (-not $SkipTests) {
    Step 'dotnet test'
    dotnet test (Join-Path $v2 'Toolbox.slnx') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'dotnet test hỏng' }
}

Step "publish NativeAOT ($Rid)"
dotnet publish (Join-Path $v2 'src/Toolbox.App/Toolbox.App.csproj') -c Release -r $Rid -o $appDir -warnaserror
if ($LASTEXITCODE -ne 0) { throw 'publish Toolbox.App hỏng (có cảnh báo trim/AOT thì cũng hỏng)' }
dotnet publish (Join-Path $v2 'tests/Toolbox.AotProbe/Toolbox.AotProbe.csproj') -c Release -r $Rid -o $probeDir -warnaserror
if ($LASTEXITCODE -ne 0) { throw 'publish Toolbox.AotProbe hỏng' }
$exe = Join-Path $appDir $exeName
$probe = Join-Path $probeDir $probeName

Step 'kiểm chức năng dưới AOT'
$ver = Invoke-Exe $exe @('version')
Check 'cli version' ($ver.Code -eq 0 -and $ver.Out.Trim().Length -gt 0) $ver.Out.Trim()

$self = Invoke-Exe $exe @('check', '--json', '--', $exe, 'mcp')
$selfJson = if ($self.Code -eq 0) { $self.Out | ConvertFrom-Json } else { $null }
$mcpTools = @('logs', 'project', 'propose_install', 'run_task', 'search', 'show', 'status', 'stop')
$names = if ($null -ne $selfJson) { @($selfJson.toolNames | Sort-Object) -join ',' } else { '' }
Check 'T-502 MCP server 8 tool, không có tool cài (AOT)' ($names -eq ($mcpTools -join ',')) "$names $($self.Err.Trim())"

$npx = Get-Command ($(if ($IsWindows) { 'npx.cmd' } else { 'npx' })) -ErrorAction SilentlyContinue
$npmCheck = $null
if ($npx) {
    $cmdArgs = if ($IsWindows) { @('check', '--json', '--', 'cmd.exe', '/c', 'npx', '-y', '@modelcontextprotocol/server-everything') }
               else { @('check', '--json', '--', $npx.Source, '-y', '@modelcontextprotocol/server-everything') }
    $r = Invoke-Exe $exe $cmdArgs -timeoutSec 240
    $npmCheck = if ($r.Code -eq 0) { $r.Out | ConvertFrom-Json } else { $null }
    Check 'T-004 kiểm server npm thật (AOT)' ($null -ne $npmCheck -and $npmCheck.toolNames -contains 'echo') "$($r.Out.Trim()) $($r.Err.Trim())"
} else {
    Write-Host '  BỎ QUA T-004: không có npx'
}

$db = Join-Path $out 'probe-fts.db'
$f = Invoke-Exe $probe @('fts5', $db)
Check 'T-006 SQLite FTS5 (AOT)' ($f.Code -eq 0 -and $f.Out -match 'fts5 ok') $f.Out.Trim()

$wdb = Join-Path $out 'probe-wal.db'
$init = Invoke-Exe $probe @('db-write', $wdb, '1', 'init')
$pa = Start-Process $probe -ArgumentList @('db-write', $wdb, '1000', 'A') -PassThru -NoNewWindow
$pb = Start-Process $probe -ArgumentList @('db-write', $wdb, '1000', 'B') -PassThru -NoNewWindow
$pa.WaitForExit(); $pb.WaitForExit()
Check 'T-006 hai tiến trình ghi WAL (AOT)' ($init.Code -eq 0 -and $pa.ExitCode -eq 0 -and $pb.ExitCode -eq 0) "A=$($pa.ExitCode) B=$($pb.ExitCode)"

$sample = Join-Path $v2 'tests/Toolbox.Core.Tests/fixtures/mise.sample.toml'
$t = Invoke-Exe $probe @('toml', $sample, 'build', 'dotnet build -c Release')
Check 'T-005 sửa mise.toml giữ chú thích (AOT)' ($t.Code -eq 0 -and $t.Out -match 'run = "dotnet build -c Release"   # giữ chú thích cuối dòng') ''

$f = Invoke-Exe $probe @('flow')
Check 'T-403…T-405 sơ đồ, flow.toml, lớp chạy (AOT)' ($f.Code -eq 0 -and $f.Out -match '^flow ok') "$($f.Out.Trim()) $($f.Err.Trim())"
$mc = Invoke-Exe $probe @('mcpcall', $exe) -timeoutSec 120
Check 'T-502 gọi tool MCP có tham số (AOT)' ($mc.Code -eq 0 -and $mc.Out -match '^mcpcall ok') "$($mc.Out.Trim()) $($mc.Err.Trim())"
$ag = Invoke-Exe $probe @('agents')
Check 'T-501 quản trị agent, duyệt chạy (AOT)' ($ag.Code -eq 0 -and $ag.Out -match '^agents ok') "$($ag.Out.Trim()) $($ag.Err.Trim())"

$c = Invoke-Exe $probe @('catalog', (Join-Path $out 'probe-catalog.db'), (Join-Path $v2 'tests/Toolbox.Core.Tests/fixtures'))
Check 'T-101…T-106 catalog (AOT)' ($c.Code -eq 0 -and $c.Out -match '^catalog ok') "$($c.Out.Trim()) $($c.Err.Trim())"

$i = Invoke-Exe $probe @('install', (Join-Path $v2 'tests/Toolbox.Core.Tests/fixtures'))
Check 'T-201…T-214 cài, nối, lệch, hash skill (AOT)' ($i.Code -eq 0 -and $i.Out -match '^install ok') "$($i.Out.Trim()) $($i.Err.Trim())"

$cliData = Join-Path $out 'cli-data'
$st = Invoke-Exe $exe @('status', '--json') @{ TOOLBOX2_DATA = $cliData }
$stOk = $false
try { $stOk = $st.Code -eq 0 -and ($st.Out | ConvertFrom-Json).installed.Count -eq 0 } catch { }
Check 'T-215 CLI status --json (AOT)' $stOk "$($st.Out.Trim()) $($st.Err.Trim())"

# T-503: shim gọi được exe AOT; run/project/propose chạy dưới AOT (dự án chưa tin: không chạy, agent không cài được).
$shimDir = Join-Path $out 'shim-bin'
$sh = Invoke-Exe $probe @('shim', $shimDir, $exe)
$viaShim = if ($sh.Code -eq 0) { Invoke-Exe $sh.Out.Trim() @('version') } else { $null }
$direct = Invoke-Exe $exe @('version')
Check 'T-503 shim toolbox gọi exe (AOT)' ($null -ne $viaShim -and $viaShim.Code -eq 0 -and $viaShim.Out.Trim() -eq $direct.Out.Trim()) "$($sh.Out.Trim()) $($sh.Err.Trim()) → $($viaShim.Out.Trim()) $($viaShim.Err.Trim())"
$proj = New-Item -ItemType Directory -Force (Join-Path $out 'cli-project')
Set-Content (Join-Path $proj 'mise.toml') "[tasks.build]`nrun = `"echo build`"`n"
$pj = Invoke-Exe $exe @('project', $proj.FullName, '--json') @{ TOOLBOX2_DATA = $cliData }
$pjOk = $false
try { $o = $pj.Out | ConvertFrom-Json; $pjOk = $pj.Code -eq 0 -and $o.trusted -eq $false -and $o.tasks[0].name -eq 'build' } catch { }
$rn = Invoke-Exe $exe @('run', 'build', '--project', $proj.FullName, '--json') @{ TOOLBOX2_DATA = $cliData }
$ad = Invoke-Exe $exe @('add', 'x', '--agent', 'a') @{ TOOLBOX2_DATA = $cliData }
Check 'T-503 CLI project/run/agent không cài (AOT)' ($pjOk -and $rn.Code -eq 3 -and $rn.Out -match 'chưa được người dùng tin' -and $ad.Code -eq 3) "project=$($pj.Code) run=$($rn.Code) add=$($ad.Code) $($pj.Err.Trim())"
$od = Invoke-Exe $exe @('outdated', '--offline', '--json') @{ TOOLBOX2_DATA = $cliData }
$pr = Invoke-Exe $exe @('prune', '--dry-run', '--json') @{ TOOLBOX2_DATA = $cliData }
$up = Invoke-Exe $exe @('update', 'x', '--agent', 'a') @{ TOOLBOX2_DATA = $cliData }
Check 'T-703/T-706 CLI outdated/prune, update từ chối agent (AOT)' ($od.Code -eq 0 -and $od.Out.Trim() -eq '[]' -and $pr.Code -eq 0 -and $pr.Out -match '"dryRun":true' -and $up.Code -eq 3) "outdated=$($od.Code) $($od.Out.Trim()) prune=$($pr.Code) update=$($up.Code)"

# T-504: skill toolbox cho agent theo dự án, dưới AOT.
$skData = Join-Path $out 'skill-data'
New-Item -ItemType Directory -Force $skData | Out-Null
$skDb = Join-Path $skData 'toolbox.db'
$null = Invoke-Exe $exe @('status', '--json') @{ TOOLBOX2_DATA = $skData }
$skAdd = Invoke-Exe $probe @('agent-add', $skDb, 'claude-code', $proj.FullName)
$sk = Invoke-Exe $probe @('skill', $skDb, 'claude-code', 'claude-code')
$skFile = Join-Path $proj.FullName '.claude/skills/toolbox/SKILL.md'
$skOk = $sk.Code -eq 0 -and (Test-Path $skFile) -and ((Get-Content $skFile -Raw) -match 'toolbox run <task> --agent claude-code')
Check 'T-504 skill toolbox cho agent (AOT)' ($skAdd.Code -eq 0 -and $skOk) "$($skAdd.Err.Trim()) $($sk.Out.Trim()) $($sk.Err.Trim())"

# T-601: nhập dữ liệu v1 (JSON tự dựng theo khoá của v1) dưới AOT: workflow thành mise.toml, v1 không bị sửa.
$v1Dir = Join-Path $out 'v1-data'
$v1Proj = Join-Path $out 'v1-proj'
Remove-Item -Recurse -Force $v1Dir, $v1Proj, (Join-Path $out 'import-data') -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $v1Dir, $v1Proj | Out-Null
$v1Ws = @{ workspaces = @(@{ id = 'w1'; name = 'Mẫu'; path = $v1Proj; bindings = @(); customs = @(@{ id = 'c1'; label = 'Chào'; commandLine = 'echo chao' })
    stacks = @(@{ id = 's1'; label = 'Dev'; steps = @(@{ kind = 'custom'; action = 'c1'; wait = 'exit' }) }) }) } | ConvertTo-Json -Depth 8
Set-Content (Join-Path $v1Dir 'workspaces.json') $v1Ws -Encoding utf8NoBOM
$v1Before = Get-Content (Join-Path $v1Dir 'workspaces.json') -Raw
$imData = Join-Path $out 'import-data'
New-Item -ItemType Directory -Force $imData | Out-Null
$im = Invoke-Exe $probe @('import-v1', (Join-Path $imData 'toolbox.db'), $v1Dir, $imData)
$imMise = Join-Path $v1Proj 'mise.toml'
$imOk = $im.Code -eq 0 -and (Test-Path $imMise) -and ((Get-Content $imMise -Raw) -match 'run = "echo chao"') -and
    ((Get-Content (Join-Path $v1Dir 'workspaces.json') -Raw) -eq $v1Before)
Check 'T-601 nhập dữ liệu v1 (AOT)' $imOk "$($im.Out.Trim()) $($im.Err.Trim())"

Step 'đo ngưỡng T-002'
$files = Get-ChildItem $appDir -File | Where-Object { $_.Extension -notin '.pdb', '.dbg' }
$totalMb = [math]::Round(($files | Measure-Object Length -Sum).Sum / 1MB, 1)
$exeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)

$canGui = $IsWindows -or $env:DISPLAY -or (Get-Command xvfb-run -ErrorAction SilentlyContinue)
$measures = @()
# Đo trên thư mục dữ liệu riêng với catalog đầy đủ (trạng thái người dùng thấy sau lần đồng bộ đầu), không phụ thuộc dữ liệu
# có sẵn trên máy chạy cổng. Đồng bộ không được (không mạng) thì đo với catalog rỗng: app tự đồng bộ ở nền, số đo ghi rõ.
$guiData = Join-Path $out 'gui-data'
$catalogItems = 0
if ($canGui) {
    if (-not (Test-Path (Join-Path $guiData 'toolbox.db'))) {
        $null = Invoke-Exe $exe @('search', 'mcp', '--sync', '--json') @{ TOOLBOX2_DATA = $guiData } -timeoutSec 300
    }
    $cnt = Invoke-Exe $probe @('catalog-count', (Join-Path $guiData 'toolbox.db'))
    if ($cnt.Code -eq 0) { $catalogItems = [int]$cnt.Out.Trim() }
}
if ($canGui) {
    for ($i = 1; $i -le $Runs; $i++) {
        $mf = Join-Path $out "startup-$i.json"
        $envs = @{ TOOLBOX_PROBE_OUT = $mf; TOOLBOX2_DATA = $guiData }
        if (-not $IsWindows -and -not $env:DISPLAY) { $null = Invoke-Exe 'xvfb-run' @('-a', $exe) $envs -timeoutSec 60 }
        else { $null = Invoke-Exe $exe @() $envs -timeoutSec 60 }
        if (Test-Path $mf) { $measures += Get-Content $mf -Raw | ConvertFrom-Json }
        else { $failures.Add("đo khởi động lần $i không ra số") }
    }
} else {
    Write-Host '  BỎ QUA đo giao diện: không có màn hình'
}

$warm = @($measures | Select-Object -Skip 1)
if ($warm.Count -eq 0) { $warm = $measures }
$startup = if ($warm) { [math]::Round(($warm | Measure-Object startupMs -Average).Average) } else { $null }
$ram = if ($warm) { [math]::Round(($warm | Measure-Object idleWorkingSetMb -Average).Average) } else { $null }

$result = [ordered]@{
    rid = $Rid
    at = (Get-Date).ToString('o')
    os = if ($measures) { $measures[0].os } else { [System.Runtime.InteropServices.RuntimeInformation]::OSDescription }
    exeMb = $exeMb
    publishFolderMb = $totalMb
    publishFiles = @($files | ForEach-Object Name)
    startupRuns = $measures
    warmStartupMs = $startup
    idleWorkingSetMb = $ram
    mcpSelfStartupMs = $selfJson.startupMs
    npmServerStartupMs = $npmCheck.startupMs
    failures = $failures
}
$result | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $out 'measure.json') -Encoding utf8

function Verdict($value, $limit) { if ($null -eq $value) { 'chưa đo' } elseif ($value -le $limit) { 'đạt' } else { 'VƯỢT' } }
$md = @"
### Số đo Toolbox v2 ($Rid)

$($result.os)

| Chỉ số | Giá trị | Ngưỡng ADR-014 D7 | Kết quả |
|---|---|---|---|
| Thư mục publish (không pdb/dbg) | $totalMb MB | ≤ 60 MB | $(Verdict $totalMb 60) |
| Riêng exe | $exeMb MB | — | — |
| Mở cửa sổ (trung bình lần nóng) | $startup ms | ≤ 1000 ms | $(Verdict $startup 1000) |
| RAM lúc rảnh (working set, catalog $catalogItems mục) | $ram MB | ≤ 150 MB | $(if ($IsWindows) { Verdict $ram 150 } else { "tham khảo: render phần mềm Xvfb/llvmpipe, ngưỡng áp trên Windows (T-002)" }) |
| MCP server tự kiểm (khởi động + tools/list) | $($selfJson.startupMs) ms | — | — |
| Server npm thật (khởi động + tools/list) | $($npmCheck.startupMs) ms | — | — |

File publish: $(($files | ForEach-Object Name) -join ', ')

Kiểm chức năng hỏng: $(if ($failures.Count) { $failures -join '; ' } else { 'không' })
"@
Set-Content (Join-Path $out 'measure.md') $md -Encoding utf8
Write-Host $md
if ($env:GITHUB_STEP_SUMMARY) { Add-Content $env:GITHUB_STEP_SUMMARY $md -Encoding utf8 }

if ($failures.Count) { Write-Host "HỎNG: $($failures -join '; ')" -ForegroundColor Red; exit 1 }
Write-Host 'XONG' -ForegroundColor Green
