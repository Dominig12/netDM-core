$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$failures = [Collections.Generic.List[string]]::new()

function Read-Text([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return '' }
    return Get-Content -LiteralPath $Path -Raw
}

function Source-Files([string] $Directory, [string] $Filter) {
    $path = Join-Path $root $Directory
    if (-not (Test-Path -LiteralPath $path)) { return @() }
    return @(Get-ChildItem -LiteralPath $path -Recurse -File -Filter $Filter |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })
}

$coreProject = Read-Text (Join-Path $root 'src/NetDM.Core/NetDM.Core.csproj')
$hostProject = Read-Text (Join-Path $root 'src/NetDM.Host/NetDM.Host.csproj')
if ($coreProject -match '<ProjectReference|NetDM\.Host|NetDM\.Services|NetRun\.') {
    $failures.Add('NetDM.Core must be a dependency-free neutral project.')
}
if ($hostProject -match 'NetDM\.Services|NetRun\.|NetDM\.ResearchExport') {
    $failures.Add('Production NetDM.Host still references a legacy/game-specific project.')
}
if ($hostProject -notmatch '\.\./NetDM\.Core/NetDM\.Core\.csproj') {
    $failures.Add('Production NetDM.Host must reference NetDM.Core.')
}

foreach ($directory in @(
    'src/NetDM.Services', 'src/NetRun.Core', 'src/NetRun.Runtime',
    'src/NetRun.Content', 'src/NetRun.Observability', 'src/NetDM.ResearchExport',
    'tests/NetRun.Tests')) {
    $path = Join-Path $root $directory
    if ((Test-Path -LiteralPath $path) -and
        @(Get-ChildItem -LiteralPath $path -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }).Count -gt 0) {
        $failures.Add("Legacy project files remain: $directory")
    }
}
foreach ($file in @(
    'contracts/ipc-1.1.json', 'contracts/ipc-1.2.json', 'contracts/station-devices.json',
    'dm/netdm_bridge_ops.g.dm', 'dm/netdm_ipc_version.g.dm', 'dm/netdm_bridge_v2.dm',
    'dm/netdm_services.dm')) {
    if (Test-Path -LiteralPath (Join-Path $root $file)) {
        $failures.Add("Legacy artifact remains: $file")
    }
}

foreach ($file in (Source-Files 'src/NetDM.Host' '*.cs')) {
    $text = Read-Text $file.FullName
    if ($text -match '\b(NetDM\.Services|NetRun|GameNetworkService|IpcContract|NETDM_IPC_MODE)\b') {
        $failures.Add("Production Host source references legacy code: $($file.Name)")
    }
}
foreach ($file in (Source-Files 'src/NetDM.Core' '*.cs')) {
    $text = Read-Text $file.FullName
    if ($text -match '\b(NetRun|NetDM\.Services|ResearchHost|Messenger|Cameras|NetShell|ApcBridges|AreaWiring|DeviceAttachment|NetworkDiagnostics)\b') {
        $failures.Add("Generic Core source contains a game/legacy domain: $($file.Name)")
    }
}

$dmText = Read-Text (Join-Path $root 'dm/netdm_bridge.dm')
if ($dmText -match 'NETDM_IPC_PROTOCOL|netdm_bridge_ops|netdm_services|NetRun|game_batch|packet_send') {
    $failures.Add('DM bridge still contains IPC 1.x or game-specific surface.')
}
if ($dmText -notmatch 'NETDM_IPC2_PROTOCOL_MAJOR' -or
    $dmText -notmatch 'NETDM_IPC2_PROTOCOL_MINOR') {
    $failures.Add('DM bridge must use the generated IPC v2 protocol defines.')
}

$contractText = Read-Text (Join-Path $root 'src/NetDM.Core/Contracts/IpcV2Contract.g.cs')
if ($contractText -notmatch 'namespace NetDM\.Core\.Contracts' -or
    $contractText -notmatch 'class IpcV2Contract') {
    $failures.Add('Generated IPC v2 contract is not in the neutral NetDM.Core namespace.')
}

$depsPath = Join-Path $root 'src/NetDM.Host/bin/Release/net10.0/NetDM.Host.deps.json'
if ((Test-Path -LiteralPath $depsPath) -and
    (Read-Text $depsPath) -match 'NetRun\.|NetDM\.Services|NetDM\.ResearchExport') {
    $failures.Add('The built production Host dependency manifest contains legacy/game assemblies.')
}

if ($failures.Count) {
    Write-Host 'ARCHITECTURE_GUARD_FAILED'
    $failures | ForEach-Object { Write-Host "  - $_" }
    exit 1
}
Write-Host 'ARCHITECTURE_GUARD_PASS core=neutral hostLegacyRefs=0 ipc=v2'
