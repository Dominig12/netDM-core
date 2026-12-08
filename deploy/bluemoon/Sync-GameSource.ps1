param(
    [Parameter(Mandatory)] [string] $GameRepository,
    [Parameter(Mandatory)] [string] $Destination
)
# Apply the same worktree inputs to a fresh archive and an incremental DreamMaker build.
# Configuration and unrelated local changes continue to come from the archived commit.
$ErrorActionPreference = 'Stop'
$GameRepository = (Resolve-Path -LiteralPath $GameRepository).Path
$Destination = (Resolve-Path -LiteralPath $Destination).Path
$commit = git -C $GameRepository rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the BlueMoon source commit.' }
$receipt = Join-Path $Destination 'netdm-source.json'
if (Test-Path -LiteralPath $receipt) {
    $previous = Get-Content -Raw -LiteralPath $receipt | ConvertFrom-Json
    if ($previous.commit -ne $commit) {
        throw "The export uses commit $($previous.commit). Create a fresh source export for $commit."
    }
}
$removed = [Collections.Generic.List[string]]::new()
$sources = foreach ($entry in Get-Content -LiteralPath (Join-Path $PSScriptRoot 'worktree-sources.txt')) {
    # A '-' entry tracks a removal from the base archive. Restoring it in the checkout restores the export too.
    $allowRemoval = $entry.StartsWith('-')
    $relative = if ($allowRemoval) { $entry.Substring(1) } else { $entry }
    $source = Join-Path $GameRepository $relative
    $output = Join-Path $Destination $relative
    if ($allowRemoval -and !(Test-Path -LiteralPath $source)) {
        if (Test-Path -LiteralPath $output -PathType Leaf) { [IO.File]::Delete($output) }
        $removed.Add($relative)
        continue
    }
    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output))
    Copy-Item -LiteralPath $source -Destination $output -Force
    [ordered]@{ path = $relative; sha256 = (Get-FileHash -LiteralPath $output).Hash.ToLowerInvariant() }
}
[ordered]@{ commit = $commit; observeSources = @($sources); removedSources = $removed.ToArray() } |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $receipt -Encoding utf8
