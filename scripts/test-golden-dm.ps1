param(
    [string] $GameRepository = '..\MOLOT-BlueMoon-Station',
    [string] $ByondBin = (Join-Path ${env:ProgramFiles(x86)} 'BYOND/bin'),
    [string] $Destination = 'TestResults/net-007/golden-dm'
)
# Compare the operation fields emitted by both generated DM codecs with the fixture used by host-ipc.ps1.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$game = (Resolve-Path -LiteralPath $GameRepository).Path
$out = Join-Path ([IO.Path]::GetFullPath($Destination, $root)) ([guid]::NewGuid().ToString('N'))
$fixture = Get-Content -Raw -LiteralPath (Join-Path $root 'tests/fixtures/ipc/golden-codec-1.2.json') | ConvertFrom-Json -AsHashtable
$dm = Join-Path $ByondBin 'dm.exe'
$dd = Join-Path $ByondBin 'dd.exe'
foreach ($tool in $dm, $dd) {
    if (-not (Test-Path -LiteralPath $tool)) { throw "BYOND tool is missing: $tool" }
}
$failures = [Collections.Generic.List[string]]::new()

function Invoke-GoldenCopy([string] $Name, [string] $SourceDirectory) {
    $copy = Join-Path $out $Name
    $null = [IO.Directory]::CreateDirectory($copy)
    foreach ($source in 'netdm_ipc_version.g.dm', 'netdm_bridge.dm', 'netdm_bridge_ops.g.dm') {
        Copy-Item -LiteralPath (Join-Path $SourceDirectory $source) -Destination $copy
    }
    Copy-Item -LiteralPath (Join-Path $root 'tests/golden-dm/golden.dm') -Destination $copy
    Copy-Item -LiteralPath (Join-Path $root "tests/golden-dm/$Name.dme") -Destination (Join-Path $copy 'world.dme')
    Push-Location $copy
    try {
        & $dm 'world.dme' *> 'dm.log'
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $copy 'world.dmb'))) {
            $failures.Add("${Name}: DreamMaker failed (exit $LASTEXITCODE)")
            return
        }
        $process = Start-Process -FilePath $dd -ArgumentList @('world.dmb', '-close', '-trusted') -WorkingDirectory $copy `
            -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $copy 'dd.log') `
            -RedirectStandardError (Join-Path $copy 'dd-error.log')
        try {
            if (-not $process.WaitForExit(30000)) {
                $process.Kill($true)
                $process.WaitForExit()
                $failures.Add("${Name}: DreamDaemon timed out")
                return
            }
            if ($process.ExitCode -ne 0) {
                $failures.Add("${Name}: DreamDaemon failed (exit $($process.ExitCode))")
                return
            }
        }
        finally { $process.Dispose() }
        $log = Join-Path $copy 'golden.log'
        if (-not (Test-Path -LiteralPath $log)) {
            $failures.Add("${Name}: golden.log was not written")
            return
        }
        $lines = @(Get-Content -LiteralPath $log)
        if ($lines -cnotcontains 'GOLDEN_DM_DONE' -or $lines -cmatch '^GOLDEN_DM_FAIL ') {
            $failures.Add("${Name}: golden world did not finish successfully")
            return
        }
        $prefix = 'GOLDEN_DM_FRAME '
        $frames = @($lines | Where-Object { $_.StartsWith($prefix, [StringComparison]::Ordinal) } |
            ForEach-Object { $_.Substring($prefix.Length) })
        $cases = @($fixture.cases | Where-Object { $Name -ceq 'game' -or -not $_.gameOnly })
        if ($frames.Count -ne $cases.Count) {
            $failures.Add("${Name}: expected $($cases.Count) frames, captured $($frames.Count)")
            return
        }
        for ($index = 0; $index -lt $cases.Count; $index++) {
            $case = $cases[$index]
            $expected = ConvertTo-Json -InputObject $case.wire -Depth 16 -Compress
            $actual = $frames[$index]
            if (-not [System.Text.Json.Nodes.JsonNode]::DeepEquals(
                [System.Text.Json.Nodes.JsonNode]::Parse($expected), [System.Text.Json.Nodes.JsonNode]::Parse($actual))) {
                $failures.Add("${Name}: $($case.name) expected $expected, captured $actual")
                return
            }
        }
        Write-Host "golden DM ${Name}: PASS ($($cases.Count) frames)"
    }
    finally { Pop-Location }
}

Write-Host "Golden DM artifacts: $out"
Invoke-GoldenCopy 'core' (Join-Path $root 'dm')
Invoke-GoldenCopy 'game' (Join-Path $game 'code/modules/netdm')
if ($failures.Count) {
    Write-Host 'GOLDEN_DM_FAILED'
    $failures | ForEach-Object { Write-Host "  - $_" }
    exit 1
}
Write-Host 'GOLDEN_DM_PASS core+game'
