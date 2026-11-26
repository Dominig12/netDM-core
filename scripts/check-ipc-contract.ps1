param(
    # Optional game checkout: when given, its vendored DM bridge (the one the game really uses) is checked
    # against the same Host operation set. Without it only netDM-core's own dm/ copy is checked.
    [string] $GameRepository,
    # Print the full operation sets instead of only the verdict.
    [switch] $Verbose
)
# Fails when the DM side can send an IPC operation the C# Host does not accept, or when a prefix guard
# (research_*, netrun_*) has no matching Host module. This is the manual contract check that the audits
# asked for: three hand-written copies of the protocol drift silently otherwise.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

function Read-Text([string] $Path) { Get-Content -LiteralPath $Path -Raw }

# ---- DM side: operations a bridge proc can put on the wire --------------------------------
function Get-DmBridgeOps([string] $Path) {
    $text = Read-Text $Path
    $literal = [regex]::Matches($text, '"op"\s*=\s*"([a-z][a-z0-9_]*)"') |
        ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
    # Control planes send the operation as a variable; the guard in front of them is the real contract.
    $prefixes = [regex]::Matches($text, 'copytext\(op,\s*1,\s*\d+\)\s*!=\s*"([a-z][a-z0-9_]*_)"') |
        ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
    $allowed = [regex]::Matches($text, 'op\s*!=\s*"([a-z][a-z0-9_]*)"') |
        ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
    [pscustomobject]@{ Path = $Path; Literal = @($literal); Prefixes = @($prefixes); Extras = @($allowed) }
}

# ---- C# side: operations the Host dispatch accepts ---------------------------------------
function Get-HostOps([string] $Root) {
    $service = Read-Text (Join-Path $Root 'src/NetDM.Host/Transport/PipeHostedService.cs')
    $accepted = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)

    # Top-level checks and the main op switch: every quoted lowercase token on an arm line or in an
    # `request.Op == "..."` comparison. Errors quoted on the same line are accepted too; over-approximation
    # can only hide a missing operation, never invent one for the DM side.
    foreach ($m in [regex]::Matches($service, 'request\.Op\s*==\s*"([a-z][a-z0-9_]*)"')) {
        $null = $accepted.Add($m.Groups[1].Value)
    }
    $switchStart = $service.IndexOf('var result = request.Op switch', [StringComparison]::Ordinal)
    if ($switchStart -lt 0) { throw 'The Host op switch was not found in PipeHostedService.cs.' }
    $switchEnd = $service.IndexOf('_ => new PipeResponse(request.Id, false, "Unknown operation.")', $switchStart,
        [StringComparison]::Ordinal)
    if ($switchEnd -lt 0) { throw 'The Host op switch end was not found.' }
    $switchText = $service.Substring($switchStart, $switchEnd - $switchStart)
    # Every arm literal, including continuation lines that carry no `=>` of their own. Error codes quoted
    # in an arm are added too; an over-approximation can only hide a missing op, never invent one.
    foreach ($m in [regex]::Matches($switchText, '"([a-z][a-z0-9_]*)"')) { $null = $accepted.Add($m.Groups[1].Value) }
    # Nested service switches (`case "publish":` and friends) and every case label in the file.
    foreach ($m in [regex]::Matches($service, 'case\s+"([a-z][a-z0-9_]*)"')) {
        $null = $accepted.Add($m.Groups[1].Value)
    }

    # Feature modules: their advertised operation lists are dispatch entries in staged mode.
    $moduleFiles = @(
        'src/NetDM.Host/Transport/HostIpcModules.cs',
        'src/NetDM.Host/Transport/NetRunIpcModule.cs')
    foreach ($file in $moduleFiles) {
        $text = Read-Text (Join-Path $Root $file)
        foreach ($block in [regex]::Matches($text, 'Operations\s*\{[^}]*\}\s*=\s*\[(.*?)\];', 'Singleline')) {
            foreach ($m in [regex]::Matches($block.Groups[1].Value, '"([a-z][a-z0-9_]*)"')) {
                $null = $accepted.Add($m.Groups[1].Value)
            }
        }
    }
    $accepted
}

$failures = [Collections.Generic.List[string]]::new()
$hostOps = Get-HostOps $root

$bridges = @(Get-DmBridgeOps (Join-Path $root 'dm/netdm_bridge.dm'))
if ($GameRepository) {
    $game = (Resolve-Path -LiteralPath $GameRepository).Path
    $vendor = Join-Path $game 'code/modules/netdm/netdm_bridge.dm'
    if (-not (Test-Path -LiteralPath $vendor)) { throw "The game bridge is missing: $vendor" }
    $bridges += Get-DmBridgeOps $vendor
}

foreach ($bridge in $bridges) {
    $name = $bridge.Path
    $unknown = @($bridge.Literal | Where-Object { -not $hostOps.Contains($_) })
    if ($unknown.Count) {
        $failures.Add("$name sends operations the Host does not accept: $($unknown -join ', ')")
    }
    if ($bridge.Prefixes.Count) {
        foreach ($prefix in $bridge.Prefixes) {
            $matching = @($hostOps | Where-Object { $_.StartsWith($prefix, [StringComparison]::Ordinal) })
            if (-not $matching.Count) {
                $failures.Add("$name uses the '$prefix' control plane, but the Host has no operation with that prefix.")
            }
        }
    }
    $extras = @($bridge.Extras | Where-Object { -not $hostOps.Contains($_) })
    if ($extras.Count) {
        $failures.Add("$name names operations the Host does not accept: $($extras -join ', ')")
    }
    if ($Verbose) {
        Write-Host "DM $name"
        Write-Host "  literal: $($bridge.Literal -join ', ')"
        Write-Host "  prefixes: $($bridge.Prefixes -join ', ')"
        Write-Host "  extras: $($bridge.Extras -join ', ')"
    }
}

if ($Verbose) {
    Write-Host "Host accepted operations: $((@($hostOps) | Sort-Object) -join ', ')"
}

if ($failures.Count) {
    Write-Host 'IPC CONTRACT FAILED'
    $failures | ForEach-Object { Write-Host "  - $_" }
    exit 1
}
Write-Host ("IPC_CONTRACT_PASS bridges={0} host_ops={1}" -f $bridges.Count, @($hostOps).Count)
