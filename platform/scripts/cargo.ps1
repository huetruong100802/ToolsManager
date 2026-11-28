# Wrapper cargo cho platform/worker. Dùng: cargo.ps1 -Probe | cargo.ps1 <cargo args...>
# Không khai báo param() để PowerShell không khớp tiền tố (vd `-p` thành `-Probe`).
$ErrorActionPreference = 'Stop'
$platformRoot = Split-Path -Parent $PSScriptRoot
$Probe = ($args.Count -eq 1 -and $args[0] -ceq '-Probe')
[string[]]$CargoArgs = @($args | ForEach-Object { [string]$_ })

# Chọn toolchain: msvc (mặc định) chỉ khi có Windows SDK, ngược lại GNU.
$sdkLib = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\Lib'
$useDefault = Test-Path $sdkLib
$toolchain = if ($useDefault) { 'default (msvc)' } else { 'stable-x86_64-pc-windows-gnu' }
[string[]]$prefix = if ($useDefault) { @() } else { @('+stable-x86_64-pc-windows-gnu') }

# GNU cần binutils (as/dlltool/ld) của mingw: thêm WinLibs (winget, mức user) vào PATH nếu có.
if (-not $useDefault) {
    $winlibs = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Packages') -Directory -Filter 'BrechtSanders.WinLibs*' -ErrorAction SilentlyContinue |
        ForEach-Object { Join-Path $_.FullName 'mingw64\bin' } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($winlibs) { $env:PATH = "$winlibs;$env:PATH" }
}

if ($Probe) {
    $dir = Join-Path ([IO.Path]::GetTempPath()) ('tbx-probe-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir | Out-Null
    try {
        Set-Location $dir
        & cargo @prefix new --bin hello --quiet
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        Set-Location (Join-Path $dir 'hello')
        & cargo @prefix run --quiet
        $code = $LASTEXITCODE
        Write-Output "toolchain: $toolchain"
        exit $code
    }
    finally {
        Set-Location $platformRoot
        Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue
    }
}

Set-Location (Join-Path $platformRoot 'worker')
& cargo @prefix @CargoArgs
exit $LASTEXITCODE
