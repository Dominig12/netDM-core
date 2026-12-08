param(
    # Second checkout. When given, the generated game copies are checked/updated too.
    [string] $GameRepository,
    # Verify without writing: exit 1 on drift (CI and `check-all`).
    [switch] $Check
)
# Keeps the game copies of shared DM files byte-identical to their canonical
# netDM-core source. The canonical file must not reference game internals; the game
# file keeps a hand-written section after the generated block for overrides.
# Usage:
#   pwsh -File scripts/gen-dm-shared.ps1 -Check
#   pwsh -File scripts/gen-dm-shared.ps1 -GameRepository C:\path\to\MOLOT-BlueMoon-Station
#   pwsh -File scripts/gen-dm-shared.ps1 -Check -GameRepository C:\path\to\MOLOT-BlueMoon-Station
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot

$shares = @(
    @{
        Name = 'netdm_services'
        Source = 'dm/netdm_services.dm'
        Target = 'code/modules/netdm/netdm_services.dm'
        # A game build must override these hooks; otherwise deferred ACKs would be lost.
        RequiredTail = @(
            '/datum/netdm_effect_dispatcher/game/command_applied(',
            '/datum/netdm_effect_dispatcher/game/observe_event(',
            '/datum/netdm_endpoint_registry/weak/make_ref(',
            '/datum/netdm_endpoint_registry/weak/resolve_ref('
        )
    }
)
# The canonical source must stay independent of game internals.
$forbidden = @('SSnetdm_observe', '/datum/netdm_service_lane', '/datum/netdm_service_endpoint',
    'capture_event', 'pending_acks', 'owner_of(')

function Get-Normalized([string] $Path) {
    $text = [IO.File]::ReadAllText($Path)
    return ($text -replace "`r`n", "`n") -replace "`r", "`n"
}

function Get-Marker([string] $Name, [string] $Which) {
    if ($Which -eq 'begin') {
        return "// >>> NETDM_SHARED $Name (generated from netDM-core/dm/$Name.dm; run scripts/gen-dm-shared.ps1)"
    }
    return "// <<< NETDM_SHARED $Name"
}

$changed = 0
$checked = 0
foreach ($share in $shares) {
    $sourcePath = Join-Path $root $share.Source
    if (-not (Test-Path -LiteralPath $sourcePath)) { throw "Canonical shared file is missing: $($share.Source)" }
    $source = (Get-Normalized $sourcePath).TrimEnd("`n")
    foreach ($token in $forbidden) {
        if ($source.Contains($token)) {
            throw "Canonical $($share.Source) references game internals ('$token'). Move that logic behind an overridable hook."
        }
    }
    $begin = Get-Marker $share.Name 'begin'
    $end = Get-Marker $share.Name 'end'
    $block = $begin + "`n" + $source + "`n" + $end + "`n"

    if (-not $GameRepository) { continue }
    $gameRoot = (Resolve-Path -LiteralPath $GameRepository).Path
    $targetPath = Join-Path $gameRoot $share.Target
    if (-not (Test-Path -LiteralPath $targetPath)) { throw "Game copy is missing: $targetPath" }
    $current = Get-Normalized $targetPath
    $beginMarkers = [regex]::Matches($current, '(?m)^' + [regex]::Escape($begin) + '$')
    $endMarkers = [regex]::Matches($current, '(?m)^' + [regex]::Escape($end) + '$')
    if ($beginMarkers.Count -ne 1 -or $endMarkers.Count -ne 1 -or $beginMarkers[0].Index -ge $endMarkers[0].Index) {
        throw "Game copy $($share.Target) must have exactly one ordered pair of generated-block markers."
    }
    $beginIndex = $beginMarkers[0].Index
    $endIndex = $endMarkers[0].Index
    $prefix = $current.Substring(0, $beginIndex)
    $tail = $current.Substring($endIndex + $end.Length)
    if ($tail.StartsWith("`n")) { $tail = $tail.Substring(1) }
    foreach ($required in $share.RequiredTail) {
        if (-not $tail.Contains($required)) {
            throw "Game copy $($share.Target) lost the required override '$required' after the generated block."
        }
    }
    $expected = $prefix + $block + $tail
    $checked++
    if (-not [string]::Equals($current, $expected, [StringComparison]::Ordinal)) {
        if ($Check) {
            throw "Drift: $($share.Target) differs from the generated block of $($share.Source). Run scripts/gen-dm-shared.ps1 -GameRepository <game>."
        }
        [IO.File]::WriteAllText($targetPath, ($prefix + $block + $tail), [Text.UTF8Encoding]::new($false))
        $changed++
        Write-Host "updated $($share.Target)"
    }
}
if ($Check) {
    Write-Host "DM_SHARED_GEN_OK files=$($shares.Count) targets=$checked"
}
elseif ($changed -eq 0) {
    Write-Host "DM_SHARED_GEN_UNCHANGED files=$($shares.Count) targets=$checked"
}
