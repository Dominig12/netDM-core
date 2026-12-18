param(
    [string] $BuildPath = "native/byond/build",
    [string] $HostDll = "src/NetDM.Host/bin/Release/net10.0/NetDM.Host.dll",
    # An already built directory with netdm_byond.dll and netdm_bridge_test.exe,
    # for example the output of native/byond/build.ps1 -Destination <dir>.
    [string] $BridgeBuild,
    # Use the portable MinGW-w64 toolchain even when Visual Studio is installed.
    [switch] $Portable
)
$ErrorActionPreference = "Stop"
Set-Location (Split-Path $PSScriptRoot)

function Assert-BridgeBin([string] $Directory) {
    foreach ($name in "netdm_byond.dll", "netdm_bridge_test.exe", "netdm_limits_test.exe", "netdm_queues_test.exe") {
        if (-not (Test-Path -LiteralPath (Join-Path $Directory $name))) {
            throw "$name is missing in $Directory. Build it with native/byond/build.ps1 -Destination $Directory."
        }
    }
}

$bin = $null
if ($BridgeBuild) {
    $bin = (Resolve-Path -LiteralPath $BridgeBuild).Path
    Write-Host "Using the prebuilt bridge in $bin"
}
else {
    # Visual Studio stays supported for machines that already have it; without it the portable
    # MinGW-w64 toolchain from native/byond/build.ps1 builds the same Win32 DLL.
    $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio/Installer/vswhere.exe"
    $major = 0
    if (-not $Portable -and (Test-Path -LiteralPath $vswhere)) {
        $vs = (& $vswhere -latest -products "*" -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationVersion)
        if ($vs) { $major = [int](($vs | Select-Object -First 1).Split('.')[0]) }
    }
    if ($major) {
        $generator = if ($major -ge 18) { "Visual Studio 18 2026" } else { "Visual Studio 17 2022" }
        Write-Host "Using native generator: $generator"
        cmake -S native/byond -B $BuildPath -G $generator -A Win32
        if ($LASTEXITCODE -ne 0) { throw "Win32 CMake configure failed" }
        cmake --build $BuildPath --config Release
        if ($LASTEXITCODE -ne 0) { throw "Win32 native compile failed" }
        $bin = Join-Path $BuildPath "Release"
    }
    else {
        Write-Host "Visual Studio C++ x86 tools not found; using the portable MinGW-w64 toolchain."
        $output = Join-Path $BuildPath "portable"
        pwsh -NoProfile -File native/byond/build.ps1 -Destination $output
        if ($LASTEXITCODE -ne 0) { throw "The portable Win32 bridge build failed." }
        $bin = (Resolve-Path -LiteralPath $output).Path
    }
}
Assert-BridgeBin $bin

$hostLog = Join-Path ([IO.Path]::GetTempPath()) "netdm-byond-host.log"
$hostPath = (Resolve-Path -LiteralPath $HostDll).Path
$runner = Start-Process dotnet -ArgumentList @($hostPath) -PassThru -RedirectStandardOutput $hostLog
try {
    $ready = $false
    for ($n = 0; $n -lt 100; $n++) {
        try {
            $health = Invoke-RestMethod "http://127.0.0.1:5087/api/health" -TimeoutSec 2
            if ($health.status -eq "ok") { $ready = $true; break }
        } catch { }
        Start-Sleep -Milliseconds 150
    }
    if (-not $ready) { throw "NetDM.Host was not healthy; $hostLog" }
    & (Join-Path $bin "netdm_bridge_test.exe")
    if ($LASTEXITCODE -ne 0) { throw "BYOND Win32 native bridge test failed" }
    # NET-021 exact boundary/lifecycle test: standalone x86 process, hosts its own pipe peer.
    Write-Host "== Win32 ABI boundary limits"
    $limitsInfo = [Diagnostics.ProcessStartInfo]::new((Resolve-Path (Join-Path $bin "netdm_limits_test.exe")).Path)
    $limitsInfo.UseShellExecute = $false
    $limitsInfo.CreateNoWindow = $true
    $limitsInfo.RedirectStandardOutput = $true
    $limitsInfo.RedirectStandardError = $true
    $limits = [Diagnostics.Process]::Start($limitsInfo)
    try {
        $stdout = $limits.StandardOutput.ReadToEndAsync()
        $stderr = $limits.StandardError.ReadToEndAsync()
        $exited = $limits.WaitForExit(60000)
        if (-not $exited) {
            $limits.Kill()
            $limits.WaitForExit()
        }
        $output = $stdout.GetAwaiter().GetResult()
        Write-Host $output
        Write-Host $stderr.GetAwaiter().GetResult()
        if (-not $exited) { throw "BYOND Win32 ABI boundary limits test timed out" }
        if ($limits.ExitCode -ne 0 -or $output -notmatch '(?m)^NETDM_LIMITS_PASS\r?$') {
            throw "BYOND Win32 ABI boundary limits test failed"
        }
    } finally {
        $limits.Dispose()
    }
    Write-Host "== Win32 queue byte budgets"
    $queuesInfo = [Diagnostics.ProcessStartInfo]::new((Resolve-Path (Join-Path $bin "netdm_queues_test.exe")).Path)
    $queuesInfo.UseShellExecute = $false
    $queuesInfo.CreateNoWindow = $true
    $queuesInfo.RedirectStandardOutput = $true
    $queuesInfo.RedirectStandardError = $true
    $queues = [Diagnostics.Process]::Start($queuesInfo)
    try {
        $stdout = $queues.StandardOutput.ReadToEndAsync()
        $stderr = $queues.StandardError.ReadToEndAsync()
        $exited = $queues.WaitForExit(60000)
        if (-not $exited) { $queues.Kill(); $queues.WaitForExit() }
        $output = $stdout.GetAwaiter().GetResult()
        Write-Host $output
        Write-Host $stderr.GetAwaiter().GetResult()
        if (-not $exited) { throw "BYOND queue byte budget test timed out" }
        if ($queues.ExitCode -ne 0 -or $output -notmatch '(?m)^NETDM_QUEUES_PASS\r?$') {
            throw "BYOND queue byte budget test failed"
        }
    } finally {
        $queues.Dispose()
    }
} catch {
    Write-Host "==== NetDM.Host stdout ===="
    if (Test-Path $hostLog) { Get-Content $hostLog -Tail 160 }
    throw
} finally {
    if (-not $runner.HasExited) { Stop-Process -Id $runner.Id -Force }
}
