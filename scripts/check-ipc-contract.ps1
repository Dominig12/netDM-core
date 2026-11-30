param(
    # Optional game checkout: when given, its vendored DM bridge, its generated operations file and the
    # MOLOT copy of the contract are checked against the same Host operation set. Without it only
    # netDM-core's own generated files and dm/ bridge are checked.
    [string] $GameRepository,
    # Print the full operation sets instead of only the verdict.
    [switch] $Verbose
)
# Fails when contracts/ipc-1.2.json drifts from the Host it describes: a JSON dm2host operation with no
# Host handler, a Host control-plane module operation missing from the contract, a hand-written copy of a
# generated bridge proc, or a stale generated file. This is the contract truth check the audits asked for:
# the generated files and the contract are the only op/proc lists, and this script is what proves it.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$contractPath = Join-Path $root 'contracts/ipc-1.2.json'
if (-not (Test-Path -LiteralPath $contractPath)) { throw "The IPC contract is missing: $contractPath" }
$contract = Get-Content -LiteralPath $contractPath -Raw | ConvertFrom-Json
$failures = [Collections.Generic.List[string]]::new()
$expectedVersion = "$($contract.protocol.major).$($contract.protocol.minor)"
if ($contract.version -ne $expectedVersion) {
    $failures.Add("contract version '$($contract.version)' must equal protocol version '$expectedVersion'.")
}
$generatedCsharp = Get-Content -LiteralPath (Join-Path $root 'src/NetDM.Services/Contracts/IpcContract.g.cs') -Raw
if ($generatedCsharp -notmatch "public const int ProtocolMajor = $($contract.protocol.major);") {
    $failures.Add("IpcContract.g.cs ProtocolMajor does not match the contract.")
}
if ($generatedCsharp -notmatch "public const int ProtocolMinor = $($contract.protocol.minor);") {
    $failures.Add("IpcContract.g.cs ProtocolMinor does not match the contract.")
}
$hostTransport = Get-Content -LiteralPath (Join-Path $root 'src/NetDM.Host/Transport/PipeHostedService.cs') -Raw
if ($hostTransport -notmatch 'IpcContract\.ProtocolMajor' -or $hostTransport -notmatch 'IpcContract\.ProtocolMinor' -or
    $hostTransport -notmatch 'AllowFramedLegacyProtocol') {
    $failures.Add('PipeHostedService.cs must gate hello on the generated protocol constants and an explicit AllowFramedLegacyProtocol mode.')
}

function Read-Text([string] $Path) { Get-Content -LiteralPath $Path -Raw }

# ---- C# side: operations the Host dispatch accepts ---------------------------------------
function Get-HostOps([string] $Root) {
    $service = Read-Text (Join-Path $Root 'src/NetDM.Host/Transport/PipeHostedService.cs')
    $accepted = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)

    # Top-level checks and the main op switch: every quoted lowercase token on an arm line or in an
    # `request.Op == "..."` comparison. Error codes quoted on the same line are accepted too;
    # over-approximation can only hide a missing operation, never invent one for the DM side.
    foreach ($m in [regex]::Matches($service, 'request\.Op\s*==\s*"([a-z][a-z0-9_]*)"')) {
        $null = $accepted.Add($m.Groups[1].Value)
    }
    $switchStart = $service.IndexOf('var result = request.Op switch', [StringComparison]::Ordinal)
    if ($switchStart -lt 0) { throw 'The Host op switch was not found in PipeHostedService.cs.' }
    $switchEnd = $service.IndexOf('_ => new PipeResponse(request.Id, false, "Unknown operation.")', $switchStart,
        [StringComparison]::Ordinal)
    if ($switchEnd -lt 0) { throw 'The Host op switch end was not found.' }
    $switchText = $service.Substring($switchStart, $switchEnd - $switchStart)
    foreach ($m in [regex]::Matches($switchText, '"([a-z][a-z0-9_]*)"')) { $null = $accepted.Add($m.Groups[1].Value) }
    foreach ($m in [regex]::Matches($service, 'case\s+"([a-z][a-z0-9_]*)"')) {
        $null = $accepted.Add($m.Groups[1].Value)
    }
    # Feature modules: their advertised operation lists are dispatch entries in staged mode.
    foreach ($operation in (Get-HostModuleOps $Root | ForEach-Object { $_.Operation })) {
        $null = $accepted.Add($operation)
    }
    $accepted
}

# Feature modules advertise their commands; every advertised name is a dispatch entry in staged mode.
function Get-HostModuleOps([string] $Root) {
    $moduleFiles = @(Get-ChildItem -LiteralPath (Join-Path $Root 'src') -Recurse -File -Filter *.cs |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } |
        Where-Object { (Read-Text $_.FullName) -match ':\s*IHostIpcModule\b' })
    if (-not $moduleFiles.Count) { throw 'No IHostIpcModule implementation was found in src.' }
    foreach ($file in $moduleFiles) {
        $text = Read-Text $file.FullName
        foreach ($block in [regex]::Matches($text, 'Operations\s*(?:\{[^}]*\}\s*=\s*|=>\s*)\[(.*?)\];', 'Singleline')) {
            foreach ($m in [regex]::Matches($block.Groups[1].Value, '"([a-z][a-z0-9_]*)"')) {
                [pscustomobject]@{ Operation = $m.Groups[1].Value; Module = $file.BaseName }
            }
        }
    }
}

# The hand-written bridge may only define the transport core, never a generated operation proc.
function Get-DefinedProcs([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { throw "The DM bridge is missing: $Path" }
    foreach ($m in [regex]::Matches((Read-Text $Path), '(?m)^\s*/datum/netdm_bridge[^\r\n]*/proc/([a-z][a-z0-9_]*)\s*\(')) {
        $m.Groups[1].Value
    }
}

$dm2host = @($contract.operations | Where-Object { $_.direction -eq 'dm2host' })
$host2dm = @($contract.operations | Where-Object { $_.direction -eq 'host2dm' })
$contractNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($op in @($contract.operations)) { $null = $contractNames.Add($op.name) }

# ---- 1. The generated files are a pure function of the contract ---------------------------
$generator = Join-Path $PSScriptRoot 'gen-ipc-contract.ps1'
try {
    if ($GameRepository) { & $generator -Check -GameRepository $GameRepository }
    else { & $generator -Check }
}
catch {
    $failures.Add("generated files are stale or missing: $($_.Exception.Message)")
}

# ---- 2. Every dm2host operation in the contract has a Host handler ------------------------
$hostOps = Get-HostOps $root
foreach ($op in $dm2host) {
    if (-not $hostOps.Contains($op.name)) {
        $failures.Add("contract operation '$($op.name)' has no Host handler (PipeHostedService dispatch or an IHostIpcModule).")
    }
}

# ---- 3. Every Host control-plane module operation is in the contract (no silent drift) ----
$moduleOps = @(Get-HostModuleOps $root)
foreach ($entry in ($moduleOps | Sort-Object Operation -Unique)) {
    if (-not $contractNames.Contains($entry.Operation)) {
        $failures.Add("$($entry.Module) advertises '$($entry.Operation)' but contracts/ipc-1.2.json does not list it.")
    }
}
foreach ($owner in $contract.moduleOwners.PSObject.Properties) {
    foreach ($operation in @($owner.Value.operations)) {
        if (-not $contractNames.Contains($operation)) {
            $failures.Add("moduleOwners.$($owner.Name) names '$operation' that the contract does not list.")
        }
        if (-not $hostOps.Contains($operation)) {
            $failures.Add("moduleOwners.$($owner.Name) names '$operation' that the Host does not accept.")
        }
    }
}
foreach ($op in $dm2host) {
    if (-not $op.wiredIn -or -not $op.dmProc) {
        $failures.Add("contract operation '$($op.name)' needs wiredIn and dmProc.")
    }
}

# ---- 4. Generated procs are not redefined by hand in the bridges -------------------------
function Get-GeneratedProcs([string] $Copy) {
    $procs = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($op in $dm2host) {
        if (@($op.copies) -contains $Copy -and $op.wiredIn -ne 'once') { $null = $procs.Add($op.dmProc) }
    }
    foreach ($alias in @($contract.procAliases)) {
        if (@($alias.copies) -contains $Copy) { $null = $procs.Add($alias.dmProc) }
    }
    $procs
}

$bridges = @([pscustomobject]@{
        Copy = 'core'
        Path = Join-Path $root 'dm/netdm_bridge.dm'
        Ops = Join-Path $root 'dm/netdm_bridge_ops.g.dm'
        Version = Join-Path $root 'dm/netdm_ipc_version.g.dm'
    })
if ($GameRepository) {
    $game = (Resolve-Path -LiteralPath $GameRepository).Path
    $bridges += [pscustomobject]@{
        Copy = 'molot'
        Path = Join-Path $game 'code/modules/netdm/netdm_bridge.dm'
        Ops = Join-Path $game 'code/modules/netdm/netdm_bridge_ops.g.dm'
        Version = Join-Path $game 'code/modules/netdm/netdm_ipc_version.g.dm'
    }
}
foreach ($bridge in $bridges) {
    $generated = Get-GeneratedProcs $bridge.Copy
    foreach ($proc in @(Get-DefinedProcs $bridge.Path)) {
        if ($generated.Contains($proc)) {
            $failures.Add("$(Split-Path $bridge.Path -Leaf) hand-defines generated proc '$proc'; operation procs belong in the generated file.")
        }
    }
    if (-not (Test-Path -LiteralPath $bridge.Ops)) {
        $failures.Add("generated operations file is missing: $($bridge.Ops)")
    }
if (-not (Test-Path -LiteralPath $bridge.Version)) {
        $failures.Add("generated protocol version file is missing: $($bridge.Version)")
    }
    else {
        $versionText = Read-Text $bridge.Version
        if ($versionText -notmatch "#define NETDM_IPC_PROTOCOL_MAJOR $($contract.protocol.major)") {
            $failures.Add("$(Split-Path $bridge.Version -Leaf) major does not match the contract.")
        }
        if ($versionText -notmatch "#define NETDM_IPC_PROTOCOL_MINOR $($contract.protocol.minor)") {
            $failures.Add("$(Split-Path $bridge.Version -Leaf) minor does not match the contract.")
        }
    }
    $bridgeText = Read-Text $bridge.Path
    if ($bridgeText -notmatch 'NETDM_IPC_PROTOCOL_MAJOR' -or $bridgeText -notmatch 'NETDM_IPC_PROTOCOL_MINOR' -or
        $bridgeText -notmatch 'session\["protocolMinor"\]\s*==\s*handshake_minor') {
        $failures.Add("$(Split-Path $bridge.Path -Leaf) must take both protocol fields from the generated header and confirm the reply before taking ownership.")
    }
    # The few operations the hand-written core still frames itself (hello, packet_receipts) must be contract members.
    foreach ($m in [regex]::Matches((Read-Text $bridge.Path), '"op"\s*=\s*"([a-z][a-z0-9_]*)"')) {
        $literal = $m.Groups[1].Value
        if (-not @($dm2host | Where-Object { $_.name -eq $literal }).Count) {
            $failures.Add("$(Split-Path $bridge.Path -Leaf) sends operation '$literal' that contracts/ipc-1.2.json does not list.")
        }
    }
}

# ---- 5. Cross-check the contract's own shape --------------------------------------------
foreach ($op in $dm2host) {
    $copies = @($op.copies)
    if ($copies.Count -eq 0 -or @($copies | Where-Object { $_ -notin @('core', 'molot') }).Count) {
        $failures.Add("contract operation '$($op.name)' needs copies from core|molot.")
    }
}

if ($Verbose) {
    Write-Host 'Contract dm2host operations:'
    foreach ($op in $dm2host) {
        Write-Host ("  {0} -> {1} ({2}; copies={3})" -f $op.dmProc, $op.name, $op.wiredIn, (@($op.copies) -join ','))
    }
    Write-Host 'Contract host2dm replies:'
    foreach ($op in $host2dm) { Write-Host ("  {0} <- {1}" -f (@($op.repliesTo) -join '|'), $op.name) }
    Write-Host 'Modules:'
    foreach ($entry in ($moduleOps | Sort-Object Operation)) {
        Write-Host ("  {0}: {1}" -f $entry.Module, $entry.Operation)
    }
    Write-Host "Host accepted operations: $((@($hostOps) | Sort-Object) -join ', ')"
}

if ($failures.Count) {
    Write-Host 'IPC CONTRACT FAILED'
    $failures | ForEach-Object { Write-Host "  - $_" }
    exit 1
}
Write-Host ("IPC_CONTRACT_PASS operations={0} dm2host={1} host_ops={2} bridges={3}" -f
    @($contract.operations).Count, $dm2host.Count, @($hostOps).Count, $bridges.Count)
