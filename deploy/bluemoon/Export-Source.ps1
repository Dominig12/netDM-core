param(
    [Parameter(Mandatory)] [string] $GameRepository,
    [Parameter(Mandatory)] [string] $Destination
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath $GameRepository).Path
$target = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $target) { throw 'Source export requires a new directory.' }
$null = [IO.Directory]::CreateDirectory($target)
$archive = [IO.Path]::GetTempFileName()
try {
    git -C $repo archive --format=tar --output=$archive HEAD
    if ($LASTEXITCODE -ne 0) { throw 'git archive failed.' }
    if ($env:OS -eq 'Windows_NT') {
        # Windows' own bsdtar: a GNU tar earlier in PATH (Git Bash) has no --options.
        & (Join-Path $env:SystemRoot 'System32\tar.exe') --options hdrcharset=UTF-8 -xf $archive -C $target
    }
    else {
        tar -xf $archive -C $target
    }
    if ($LASTEXITCODE -ne 0) { throw 'Source extraction failed.' }
}
finally { [IO.File]::Delete($archive) }

& (Join-Path $PSScriptRoot 'Sync-GameSource.ps1') -GameRepository $repo -Destination $target
# The legacy game's Dockerfile excludes SQL. This export already contains only release inputs.
[IO.File]::WriteAllText((Join-Path $target '.dockerignore'), ".git`nnode_modules`ntgui/node_modules`n")
