param(
    [Parameter(Mandatory)] [string] $GameRepository,
    [Parameter(Mandatory)] [string] $BuildDirectory,
    [string] $DreamMaker = (Join-Path ${env:ProgramFiles(x86)} 'BYOND/bin/dm.exe'),
    # Default: the hermetic unit-test profile. ('CBT','LOWMEMORYMODE') gives a playable runtime station.
    [string[]] $Defines = @('CBT', 'CIBUILDING', 'LOWMEMORYMODE', 'UNIT_TEST_PROFILE_HERMETIC'),
    # Copies the built TGUI bundle (tgui/public) next to the DMB.
    [switch] $WithTgui
)
# Refreshes the netDM worktree files in a tree made by deploy/bluemoon/Export-Source.ps1 (same game
# commit) and compiles tgstation.m.dmb in place. The existing tgstation.rsc is renamed to
# tgstation.m.rsc and reused, so the build needs little extra disk space.
# Run it from a short path: DreamMaker hits MAX_PATH in deep directories. Then use test-bluemoon-unit.ps1.
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath $GameRepository).Path
$build = (Resolve-Path -LiteralPath $BuildDirectory).Path
# `pwsh -File` passes a list as one comma-separated string.
$Defines = @($Defines | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
& (Join-Path $PSScriptRoot '../deploy/bluemoon/Sync-GameSource.ps1') -GameRepository $repo -Destination $build
if ($WithTgui) {
    foreach ($asset in 'tgui.html', 'tgui.bundle.js', 'tgui.bundle.css', 'tgui-panel.bundle.js', 'tgui-panel.bundle.css') {
        $target = Join-Path $build "tgui/public/$asset"
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        Copy-Item -LiteralPath (Join-Path $repo "tgui/public/$asset") -Destination $target -Force
    }
}
if ($Defines -notcontains 'LOWMEMORYMODE') {
    # Without LOWMEMORYMODE the world compiles in the NanoMap images. The game renders them
    # (tools/nanomaps/render.cjs) and git ignores them, so an export has none: they come from the checkout,
    # with the manifest they were rendered for.
    $manifestFile = 'code/modules/asset_cache/assets/nanomaps.dm'
    Copy-Item -LiteralPath (Join-Path $repo $manifestFile) -Destination (Join-Path $build $manifestFile) -Force
    $missing = @()
    foreach ($match in [regex]::Matches([IO.File]::ReadAllText((Join-Path $repo $manifestFile)), "'(icons/_nanomaps/[^']+\.png)'")) {
        $image = $match.Groups[1].Value
        $source = Join-Path $repo $image
        if (-not (Test-Path -LiteralPath $source)) {
            $missing += $image
            continue
        }
        $target = Join-Path $build $image
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        Copy-Item -LiteralPath $source -Destination $target -Force
    }
    if ($missing.Count) {
        throw "$($missing.Count) NanoMap images are missing in $repo (for example $($missing[0])). " +
            "Render them there: node tools/nanomaps/render.cjs --incremental (play-bluemoon.ps1 does it)."
    }
}
if ($Defines -contains 'UNIT_TEST_PROFILE_HERMETIC') {
    # The hermetic unit-test profile loads CentCom_hermetic.dmm. The game's build.js generates it and git
    # ignores it, so a fresh checkout has none: then it is cut here the same way (the TGM map's z1 blocks).
    $hermetic = Join-Path $build '_maps/map_files/generic/CentCom_hermetic.dmm'
    $generated = Join-Path $repo '_maps/map_files/generic/CentCom_hermetic.dmm'
    if (Test-Path -LiteralPath $generated) {
        Copy-Item -LiteralPath $generated -Destination $hermetic -Force
    }
    else {
        $map = [IO.File]::ReadAllText((Join-Path $build '_maps/map_files/generic/CentCom.dmm'))
        $first = [regex]::Match($map, '(?m)^\(\d+,\d+,\d+\) = \{"')
        if (-not $first.Success) { throw 'CentCom.dmm is not in TGM format; cannot cut z1 out of it.' }
        $blocks = [regex]::Split($map.Substring($first.Index), '(?m)^(?=\(\d+,\d+,\d+\) = \{")')
        $kept = @($blocks | Where-Object { $_ -match '^\(\d+,\d+,1\) = \{"' })
        if ($kept.Count -eq 0) { throw 'CentCom.dmm has no z1 blocks.' }
        [IO.File]::WriteAllText($hermetic, $map.Substring(0, $first.Index) + ($kept -join ''))
    }
}
$header = ($Defines | ForEach-Object { "#define $_`n" }) -join ''
$dme = Join-Path $build 'tgstation.m.dme'
[IO.File]::WriteAllText($dme, $header + [IO.File]::ReadAllText((Join-Path $build 'tgstation.dme')))
$rsc = Join-Path $build 'tgstation.rsc'
$testRsc = Join-Path $build 'tgstation.m.rsc'
if ((Test-Path -LiteralPath $rsc) -and -not (Test-Path -LiteralPath $testRsc)) { Move-Item -LiteralPath $rsc -Destination $testRsc }
Push-Location $build
try {
    $output = & $DreamMaker 'tgstation.m.dme' 2>&1 | Out-String
    $code = $LASTEXITCODE
}
finally { Pop-Location }
$output -split "`n" | Where-Object { $_ -match 'error|warning|tgstation\.m\.dmb' } | Select-Object -Last 40
if ($code -ne 0 -or $output -notmatch ' - 0 errors, 0 warnings') { throw "DreamMaker failed with exit code $code." }
Write-Host "UNIT_DMB_READY defines=$($Defines -join ',')"
