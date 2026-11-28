# Kiểm toàn bộ ToolBox Platform G1 (plan P10). Dừng ngay ở bước đầu tiên fail.
# Dùng: pwsh -NoProfile -File platform/scripts/verify.ps1
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$platformRoot = Split-Path -Parent $PSScriptRoot
$cargo = Join-Path $PSScriptRoot 'cargo.ps1'

$steps = @(
    @{ Name = 'dotnet test';  Run = { & dotnet test (Join-Path $platformRoot 'ToolBox.Platform.slnx') --nologo } },
    @{ Name = 'cargo test';   Run = { & pwsh -NoProfile -File $cargo test --workspace } },
    @{ Name = 'cargo build';  Run = { & pwsh -NoProfile -File $cargo build --workspace } },
    @{ Name = 'e2e (E1-E18)'; Run = { & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'e2e.ps1') } }
)
$sw = [Diagnostics.Stopwatch]::StartNew()
foreach ($s in $steps) {
    Write-Host "`n=== $($s.Name) ===" -ForegroundColor Cyan
    $t = [Diagnostics.Stopwatch]::StartNew()
    & $s.Run
    if ($LASTEXITCODE -ne 0) {
        Write-Host "VERIFY FAIL: $($s.Name) (exit $LASTEXITCODE)" -ForegroundColor Red
        exit $LASTEXITCODE
    }
    Write-Host "OK $($s.Name) ($([math]::Round($t.Elapsed.TotalSeconds))s)" -ForegroundColor Green
}
Write-Host "`nVERIFY PASS ($([math]::Round($sw.Elapsed.TotalSeconds))s)" -ForegroundColor Green
exit 0
