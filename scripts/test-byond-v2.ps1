param(
    [Parameter(Mandatory)] [string] $BridgeDll,
    [string] $ByondBin = (Join-Path ${env:ProgramFiles(x86)} 'BYOND/bin'),
    [string] $HostDll = 'src/NetDM.Host/bin/Release/net10.0/NetDM.Host.dll'
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Use pwsh on native Windows for this test.' }

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$hostPath = (Resolve-Path -LiteralPath $HostDll).Path
$work = [IO.Directory]::CreateTempSubdirectory('netdm-v2-world-').FullName
$pipe = 'netdm-v2-world-' + [guid]::NewGuid().ToString('N')
foreach ($file in @(
    'tests/byond-world/v2.dme', 'tests/byond-world/v2.dm',
    'dm/netdm_ipc_v2_version.g.dm', 'dm/netdm_bridge.dm', 'dm/ssnetdm.dm')) {
    $name = Split-Path $file -Leaf
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination (Join-Path $work $name)
}
Copy-Item -LiteralPath $BridgeDll -Destination (Join-Path $work 'netdm_byond.dll')
Set-Content -LiteralPath (Join-Path $work 'bridge-path.dm') -Value '#define NETDM_DLL "./netdm_byond.dll"'

function Start-Child([string] $Executable, [string[]] $Arguments, [string] $Directory) {
    $info = [Diagnostics.ProcessStartInfo]::new($Executable)
    $info.WorkingDirectory = $Directory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.Environment['NETDM_PIPE_NAME'] = $pipe
    $info.Environment['NetDM__HttpPort'] = '0'
    $info.Environment['NetDM__Authority__MaxPendingRequests'] = '64'
    $info.Environment['NetDM__Authority__MaxEvents'] = '256'
    $info.Environment['Logging__LogLevel__Default'] = 'Error'
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($info)
    return @{
        Process = $process
        Stdout = $process.StandardOutput.ReadToEndAsync()
        Stderr = $process.StandardError.ReadToEndAsync()
    }
}

function Stop-Child($Child) {
    if ($null -eq $Child) { return }
    if (-not $Child.Process.HasExited) {
        $Child.Process.Kill($true)
        $Child.Process.WaitForExit()
    }
    $Child.Process.Dispose()
}

$compiler = $hostProcess = $daemon = $null
try {
    $compiler = Start-Child (Join-Path $ByondBin 'dm.exe') @('v2.dme') $work
    if (-not $compiler.Process.WaitForExit(30000)) { throw 'DreamMaker timed out.' }
    $compileOut = $compiler.Stdout.GetAwaiter().GetResult()
    Write-Host $compileOut
    if ($compiler.Process.ExitCode -ne 0) {
        Write-Host $compiler.Stderr.GetAwaiter().GetResult()
        throw 'DreamMaker compilation failed for v2 world.'
    }

    $hostProcess = Start-Child (Get-Command dotnet -ErrorAction Stop).Source @($hostPath) $root
    $daemon = Start-Child (Join-Path $ByondBin 'dd.exe') @('v2.dmb', '0', '-trusted', '-invisible', '-close') $work
    if (-not $daemon.Process.WaitForExit(90000)) { throw 'DreamDaemon v2 world timed out.' }
    $log = Get-Content -Raw -LiteralPath (Join-Path $work 'v2.log')
    Write-Host $log
    if ($daemon.Process.ExitCode -ne 0 -or
        $log -notmatch '(?m)^NETDM_V2_DM_PASS\r?$' -or
        $log -match 'NETDM_V2_DM_FAIL|runtime error' -or
        $log -notmatch 'NETDM_V2_DM_GENERIC_RPC_PASS' -or
        $log -notmatch 'NETDM_V2_DM_SNAPSHOT_PASS' -or
        $log -notmatch 'NETDM_V2_DM_RECONNECT_PASS') {
        $exitCode = $daemon.Process.ExitCode
        Stop-Child $daemon; $daemon = $null
        Stop-Child $hostProcess; $hostProcess = $null
        throw "Real DreamDaemon IPC v2 smoke failed, exit code $exitCode."
    }
}
finally {
    Stop-Child $compiler
    Stop-Child $daemon
    Stop-Child $hostProcess
    Write-Host "IPC v2 world artifacts: $work"
}
