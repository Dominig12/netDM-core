param(
    # The machine-readable contract. Every generated file is a pure function of it.
    [string] $ContractPath = (Join-Path (Split-Path $PSScriptRoot -Parent) 'contracts/ipc-1.2.json'),
    # When given, the vendored MOLOT copy is generated/checked beside the game bridge too.
    [string] $GameRepository,
    # Regenerate into memory and compare with the committed files; never writes.
    [switch] $Check
)
# Generates the DM bridge operations and the C# wire constants from contracts/ipc-1.1.json.
# The generator is deterministic: the same contract always produces byte-identical output.
# Use -Check in CI; exit code 1 (throw) means a committed generated file is missing or stale.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not (Test-Path -LiteralPath $ContractPath)) {
    throw "The IPC contract is missing: $ContractPath"
}
$contract = Get-Content -LiteralPath $ContractPath -Raw | ConvertFrom-Json

$utf8 = [Text.UTF8Encoding]::new($false)
$validCopies = @('core', 'molot')
$validDirections = @('dm2host', 'host2dm')
$validWiredIn = @('staged', 'legacy', 'once')
$validKinds = @('text', 'u64text', 'int', 'bool', 'list', 'json', 'const')
$indentByCopy = @{ core = '    '; molot = "`t" }

function Test-HasProperty($Object, [string] $Name) {
    return $null -ne $Object.PSObject.Properties[$Name]
}

function ConvertTo-PascalCase([string] $Value) {
    $parts = $Value -split '_'
    return (@($parts | ForEach-Object {
                if ($_.Length) { $_.Substring(0, 1).ToUpperInvariant() + $_.Substring(1) }
            }) -join '')
}

function Assert-Contract {
    $errors = [Collections.Generic.List[string]]::new()
    if ($contract.contract -ne 'netdm-ipc') { $errors.Add("contract must be 'netdm-ipc'.") }
    $expectedVersion = "$($contract.protocol.major).$($contract.protocol.minor)"
    if ($contract.version -ne $expectedVersion) { $errors.Add("version must match protocol.major.protocol.minor ($expectedVersion).") }
    foreach ($key in @('major', 'minor')) {
        if (-not (Test-HasProperty $contract.protocol $key)) { $errors.Add("protocol.$key is required.") }
    }
    foreach ($property in $contract.protocol.PSObject.Properties) {
        if ($property.Value -isnot [int] -and $property.Value -isnot [long]) {
            $errors.Add("protocol.$($property.Name) must be an integer.")
        }
    }
    if (@($contract.errorCodes).Count -eq 0) { $errors.Add('errorCodes must not be empty.') }
    if (@($contract.errorCodes | Sort-Object -Unique).Count -ne @($contract.errorCodes).Count) {
        $errors.Add('errorCodes must not repeat.')
    }

    $operations = @($contract.operations)
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($op in $operations) {
        if ($op.name -notmatch '^[a-z][a-z0-9_]*$') { $errors.Add("invalid operation name '$($op.name)'."); continue }
        if (-not $names.Add($op.name)) { $errors.Add("duplicate operation '$($op.name)'.") }
        if ($validDirections -notcontains $op.direction) { $errors.Add("$($op.name): invalid direction '$($op.direction)'.") }
        if (@($op.copies).Count -eq 0 -or @($op.copies | Where-Object { $validCopies -notcontains $_ }).Count) {
            $errors.Add("$($op.name): copies must be a non-empty subset of core|molot.")
        }
        if ($op.direction -eq 'host2dm') {
            if (Test-HasProperty $op 'fields') { $errors.Add("$($op.name): a host2dm reply document uses wireKeys, not fields.") }
            if (@($op.wireKeys).Count -eq 0) { $errors.Add("$($op.name): wireKeys are required for a host2dm reply.") }
            continue
        }
        if ($validWiredIn -notcontains $op.wiredIn) { $errors.Add("$($op.name): invalid wiredIn '$($op.wiredIn)'.") }
        if (-not (Test-HasProperty $op 'dmProc')) { $errors.Add("$($op.name): dmProc is required for a dm2host operation.") }
        if ((Test-HasProperty $op 'requires') -and @($op.requires | Where-Object { $_ -notmatch '^[a-z][a-z0-9_]*$' }).Count) {
            $errors.Add("$($op.name): requires must name DM parameters.")
        }
        foreach ($field in @($op.fields)) {
            if (-not (Test-HasProperty $field 'json') -or $field.json -notmatch '^[a-z][A-Za-z0-9]*$') {
                $errors.Add("$($op.name): every field needs a camelCase json name.")
            }
            if ($validKinds -notcontains $field.kind) { $errors.Add("$($op.name)/$($field.json): invalid kind '$($field.kind)'.") }
            if ($field.kind -eq 'const') {
                if (-not (Test-HasProperty $field 'const')) { $errors.Add("$($op.name)/$($field.json): const needs a value.") }
            }
            elseif (-not (Test-HasProperty $field 'dm') -or $field.dm -notmatch '^[a-z][a-z0-9_]*$') {
                $errors.Add("$($op.name)/$($field.json): dm is required for kind '$($field.kind)'.")
            }
            if ((Test-HasProperty $field 'wire') -and $field.wire -notmatch '^[a-z][a-z0-9_]* \? [0-9]+ : [0-9]+$') {
                $errors.Add("$($op.name)/$($field.json): wire must be a 'name ? 1 : 0' expression.")
            }
            if (Test-HasProperty $field 'param') {
                if ($field.param -isnot [bool]) { $errors.Add("$($op.name)/$($field.json): param must be a boolean.") }
                if (-not $field.param -and (Test-HasProperty $field 'default')) {
                    $errors.Add("$($op.name)/$($field.json): a non-parameter field cannot have a default.")
                }
            }
        }
        # A generated proc needs at least one field that names its DM parameter; the family procs are generated separately.
        if (-not (Test-HasProperty $op 'family') -and $op.wiredIn -eq 'staged' -and -not (Test-HasProperty $op 'fields')) {
            $errors.Add("$($op.name): a staged operation needs fields.")
        }
    }

    foreach ($family in @($operations | Where-Object { Test-HasProperty $_ 'family' } | Group-Object { "$($_.family)|$($_.dmProc)|$($_.wiredIn)" })) {
        $members = @($family.Group)
        if ($members.Count -eq 0) { continue }
        $familyName = $members[0].family
        if ($familyName -notmatch '^[a-z][a-z0-9_]*$') { $errors.Add("invalid family '$familyName'.") }
        if (@($members | ForEach-Object { $_.dmProc } | Sort-Object -Unique).Count -ne 1) {
            $errors.Add("family '$familyName' must be sent through one proc.")
        }
    }
    $procs = @{}
    foreach ($op in @($operations | Where-Object { $_.direction -eq 'dm2host' -and -not (Test-HasProperty $_ 'family') })) {
        $key = "$($op.wiredIn)|$($op.dmProc)"
        if ($procs.ContainsKey($key) -and $procs[$key] -ne $op.name) {
            $errors.Add("$($op.name): proc '$($op.dmProc)' is already generated for $($procs[$key]).")
        }
        $procs[$key] = $op.name
    }
    foreach ($alias in @($contract.procAliases)) {
        if (-not (Test-HasProperty $alias 'operation') -or -not $names.Contains($alias.operation)) {
            $errors.Add("procAlias $($alias.dmProc): operation '$($alias.operation)' does not exist.")
            continue
        }
        if (-not (Test-HasProperty $alias 'dmProc') -or $alias.dmProc -notmatch '^[a-z][a-z0-9_]*$') {
            $errors.Add('procAlias: dmProc is required.')
        }
        if (@($alias.copies | Where-Object { $validCopies -notcontains $_ }).Count) {
            $errors.Add("procAlias $($alias.dmProc): invalid copies.")
        }
        if ($validWiredIn -notcontains $alias.wiredIn) { $errors.Add("procAlias $($alias.dmProc): invalid wiredIn.") }
        $target = @($operations | Where-Object { $_.name -eq $alias.operation })[0]
        foreach ($copy in @($alias.copies)) {
            if (@($target.copies) -notcontains $copy) {
                $errors.Add("procAlias $($alias.dmProc): copy '$copy' is not generated for '$($alias.operation)'.")
            }
            $clash = @($operations | Where-Object {
                    $_.direction -eq 'dm2host' -and $_.dmProc -eq $alias.dmProc -and @($_.copies) -contains $copy -and
                    $_.wiredIn -eq $alias.wiredIn
                })
            if ($clash.Count) {
                $errors.Add("procAlias $($alias.dmProc): a generated operation already defines that proc.")
            }
        }
    }
    if ($errors.Count) {
        throw ("The IPC contract is invalid:`n  - " + ($errors -join "`n  - "))
    }
}

function Get-DmDefault([object] $Field) {
    if (-not (Test-HasProperty $Field 'default')) { return $null }
    $value = $Field.default
    if ($null -eq $value) { return 'null' }
    if ($value -is [bool]) { return $(if ($value) { 'TRUE' } else { 'FALSE' }) }
    if ($value -is [string]) { return '"' + $value + '"' }
    return [string]$value
}

function Get-DmWireValue([object] $Field) {
    if (Test-HasProperty $Field 'wire') { return $Field.wire }
    switch ($Field.kind) {
        'text' { return $Field.dm }
        'u64text' { return "num2text($($Field.dm), 16)" }
        'int' { return $Field.dm }
        'bool' { return "!!$($Field.dm)" }
        'list' { return $Field.dm }
        'json' { return $Field.dm }
        'const' {
            $value = $Field.const
            if ($value -is [bool]) { return $(if ($value) { 'TRUE' } else { 'FALSE' }) }
            if ($value -is [string]) { return '"' + $value + '"' }
            return [string]$value
        }
        default { throw "Unknown field kind '$($Field.kind)' for '$($Field.json)'." }
    }
}

function Get-DmParameters([object[]] $Fields) {
    $parameters = foreach ($field in $Fields) {
        if ($field.kind -eq 'const') { continue }
        if ((Test-HasProperty $field 'param') -and -not $field.param) { continue }
        $name = $field.dm
        if ($field.kind -eq 'list') { $name = "list/$name" }
        $default = Get-DmDefault $field
        if ($null -ne $default) { "$name = $default" } else { $name }
    }
    return (@($parameters) -join ', ')
}

function Get-DmProcPath([string] $WiredIn, [string] $Copy) {
    if ($WiredIn -eq 'legacy') { return '/datum/netdm_bridge/proc' }
    return '/datum/netdm_bridge/v1/staged/proc'
}

function Add-DmProc([Collections.Generic.List[string]] $Lines, [string] $Header, [string] $Indent,
    [object] $Operation, [object[]] $Fields, [string] $ProcOp) {
    $Lines.Add("$Header/$($Operation.dmProc)($(Get-DmParameters $Fields))")
    if ($null -ne $Operation.PSObject.Properties['requires']) {
        foreach ($required in @($Operation.requires)) {
            $Lines.Add("${Indent}if(!$required)")
            $Lines.Add("${Indent}${Indent}return null")
        }
    }
    $requiredFields = @($Fields | Where-Object { $_.kind -eq 'const' -or -not (Test-HasProperty $_ 'optional') })
    $optionalFields = @($Fields | Where-Object { $_.kind -ne 'const' -and (Test-HasProperty $_ 'optional') })
    $entries = @($requiredFields | ForEach-Object { '"' + $_.json + '" = ' + (Get-DmWireValue $_) })
    $opening = "${Indent}return request(list(`"op`" = `"$ProcOp`""
    if (-not $entries.Count) {
        $Lines.Add("$opening))")
        return
    }
    if ($optionalFields.Count) {
        $Lines.Add("${Indent}var/list/fields = list(`"op`" = `"$ProcOp`",")
        for ($i = 0; $i -lt $entries.Count; $i++) {
            $suffix = if ($i -eq $entries.Count - 1) { ')' } else { ',' }
            $Lines.Add("${Indent}${Indent}$($entries[$i])$suffix")
        }
        foreach ($field in $optionalFields) {
            $Lines.Add("${Indent}if($($field.dm))")
            $Lines.Add("${Indent}${Indent}fields[`"$($field.json)`"] = $(Get-DmWireValue $field)")
        }
        $Lines.Add("${Indent}return request(fields)")
        return
    }
    $Lines.Add("$opening,")
    for ($i = 0; $i -lt $entries.Count; $i++) {
        $separator = if ($i -eq $entries.Count - 1) { '))' } else { ',' }
        $Lines.Add("${Indent}${Indent}$($entries[$i])$separator")
    }
}

function New-DmOperations([string] $Copy) {
    $indent = $indentByCopy[$Copy]
    $lines = [Collections.Generic.List[string]]::new()
    $lines.Add('// <auto-generated by scripts/gen-ipc-contract.ps1 from contracts/ipc-1.2.json. DO NOT EDIT.>')
    if ($Copy -eq 'core') {
        $lines.Add('// IPC 1.2 DM bridge operations for the netDM-core copy (dm/netdm_bridge.dm).')
    }
    else {
        $lines.Add('// IPC 1.2 DM bridge operations for the MOLOT-BlueMoon-Station copy (code/modules/netdm/netdm_bridge.dm).')
    }
    $lines.Add('')
    $emittedFamilies = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($op in @($contract.operations)) {
        if ($op.direction -ne 'dm2host' -or @($op.copies) -notcontains $Copy -or $op.wiredIn -eq 'once') { continue }
        $procHeader = Get-DmProcPath $op.wiredIn $Copy
        if (Test-HasProperty $op 'family') {
            $familyKey = "$($op.family)|$($op.dmProc)|$($op.wiredIn)"
            if ($emittedFamilies.Add($familyKey)) {
                $members = @($contract.operations | Where-Object {
                        (Test-HasProperty $_ 'family') -and $_.family -eq $op.family -and $_.dmProc -eq $op.dmProc -and
                        $_.wiredIn -eq $op.wiredIn -and @($_.copies) -contains $Copy
                    } | Sort-Object { $_.name })
                $prefix = "$($op.family)_"
                $extras = @($members | Where-Object { -not $_.name.StartsWith($prefix, [StringComparison]::Ordinal) } |
                        ForEach-Object { $_.name } | Sort-Object)
                $guard = "(copytext(op, 1, $($prefix.Length + 1)) != `"$prefix`""
                foreach ($extra in $extras) { $guard += " && op != `"$extra`"" }
                $guard += ')'
                $lines.Add("$procHeader/$($op.dmProc)(op, list/payload)")
                $lines.Add("${indent}if(!istext(op) || !islist(payload) || $guard)")
                $lines.Add("${indent}${indent}return null")
                $lines.Add("${indent}return request(list(`"op`" = op, `"payload`" = payload))")
                $lines.Add('')
            }
        }
        else {
            Add-DmProc -Lines $lines -Header $procHeader -Indent $indent -Operation $op -Fields @($op.fields) -ProcOp $op.name
            $lines.Add('')
        }
        foreach ($alias in @($contract.procAliases | Where-Object { $_.operation -eq $op.name -and @($_.copies) -contains $Copy })) {
            $aliasOp = [pscustomobject]@{ dmProc = $alias.dmProc; requires = @() }
            Add-DmProc -Lines $lines -Header $procHeader -Indent $indent -Operation $aliasOp -Fields @($alias.fields) -ProcOp $op.name
            $lines.Add('')
        }
    }
    while ($lines.Count -gt 0 -and $lines[$lines.Count - 1] -eq '') { $lines.RemoveAt($lines.Count - 1) }
    return ($lines -join "`n") + "`n"
}

function New-CSharpContract {
    $lines = [Collections.Generic.List[string]]::new()
    $lines.Add('// <auto-generated />')
    $lines.Add('// Generated by scripts/gen-ipc-contract.ps1 from contracts/ipc-1.2.json. Do not edit.')
    $lines.Add('namespace NetDM.Services;')
    $lines.Add('')
    $lines.Add('/// <summary>Wire protocol constants of the netDM DM-to-Host IPC contract (IPC 1.2).</summary>')
    $lines.Add('public static class IpcContract')
    $lines.Add('{')
    $lines.Add("    public const int ProtocolMajor = $($contract.protocol.major);")
    $lines.Add("    public const int ProtocolMinor = $($contract.protocol.minor);")
    $protocolNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $protocolNames.Add('ProtocolMajor') | Out-Null
    $protocolNames.Add('ProtocolMinor') | Out-Null
    $protocolLines = foreach ($property in ($contract.protocol.PSObject.Properties | Where-Object { $_.Name -notin @('major', 'minor') })) {
        $name = ConvertTo-PascalCase $property.Name
        if (-not $protocolNames.Add($name)) { throw "Duplicate C# protocol constant '$name'." }
        "    public const int $name = $($property.Value);"
    }
    foreach ($line in @($protocolLines | Sort-Object)) { $lines.Add($line) }
    $lines.Add('')
    $lines.Add('    /// <summary>Operations the DM bridge may send to the Host.</summary>')
    $lines.Add('    public static readonly IReadOnlySet<string> DmToHost = new HashSet<string>(StringComparer.Ordinal)')
    $lines.Add('    {')
    foreach ($name in @($contract.operations | Where-Object { $_.direction -eq 'dm2host' } | ForEach-Object { $_.name } | Sort-Object)) {
        $lines.Add("        `"$name`",")
    }
    $lines.Add('    };')
    $lines.Add('')
    $lines.Add('    /// <summary>Reply documents the Host may send back to the bridge.</summary>')
    $lines.Add('    public static readonly IReadOnlySet<string> HostToDm = new HashSet<string>(StringComparer.Ordinal)')
    $lines.Add('    {')
    foreach ($name in @($contract.operations | Where-Object { $_.direction -eq 'host2dm' } | ForEach-Object { $_.name } | Sort-Object)) {
        $lines.Add("        `"$name`",")
    }
    $lines.Add('    };')
    $lines.Add('')
    $lines.Add('    /// <summary>Closed list of codes the transport and control-plane modules answer with.</summary>')
    $lines.Add('    public static readonly IReadOnlyList<string> ErrorCodes =')
    $lines.Add('    [')
    foreach ($code in @($contract.errorCodes | Sort-Object)) { $lines.Add("        `"$code`",") }
    $lines.Add('    ];')
    $lines.Add('}')
    $lines.Add('')
    $lines.Add('/// <summary>Every IPC operation name of the DM bridge contract.</summary>')
    $lines.Add('public static class IpcOperations')
    $lines.Add('{')
    $operationNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $constLines = foreach ($op in ($contract.operations | Sort-Object { $_.name })) {
        $constName = ConvertTo-PascalCase $op.name
        if (-not $operationNames.Add($constName)) { throw "Duplicate C# operation constant '$constName'." }
        "    public const string $constName = `"$($op.name)`";"
    }
    foreach ($line in @($constLines)) { $lines.Add($line) }
    $lines.Add('}')
    return ($lines -join "`n") + "`n"
}

function New-DmVersion([string] $Copy) {
    $lines = [Collections.Generic.List[string]]::new()
    $lines.Add('// <auto-generated by scripts/gen-ipc-contract.ps1 from contracts/ipc-1.2.json. DO NOT EDIT.>')
    $lines.Add("// Application protocol version shared by the Host and both DM bridge copies ($Copy).")
    $lines.Add('// Transport mode name v1 selects framing; the minor below identifies the wire semantics.')
    $lines.Add('#ifndef NETDM_IPC_PROTOCOL_MAJOR')
    $lines.Add("#define NETDM_IPC_PROTOCOL_MAJOR $($contract.protocol.major)")
    $lines.Add('#endif')
    $lines.Add('#ifndef NETDM_IPC_PROTOCOL_MINOR')
    $lines.Add("#define NETDM_IPC_PROTOCOL_MINOR $($contract.protocol.minor)")
    $lines.Add('#endif')
    $lines.Add('')
    return ($lines -join "`n")
}
function Get-NormalizedText([string] $Path) {
    return ([IO.File]::ReadAllText($Path) -replace "`r`n", "`n")
}

Assert-Contract

$targets = [Collections.Generic.List[object]]::new()
$targets.Add([pscustomobject]@{
        Path     = Join-Path $root 'src/NetDM.Services/Contracts/IpcContract.g.cs'
        Relative = 'src/NetDM.Services/Contracts/IpcContract.g.cs'
        Content  = New-CSharpContract
    })
$targets.Add([pscustomobject]@{
        Path     = Join-Path $root 'dm/netdm_bridge_ops.g.dm'
        Relative = 'dm/netdm_bridge_ops.g.dm'
        Content  = New-DmOperations 'core'
    })
$targets.Add([pscustomobject]@{
        Path     = Join-Path $root 'dm/netdm_ipc_version.g.dm'
        Relative = 'dm/netdm_ipc_version.g.dm'
        Content  = New-DmVersion 'core'
    })
if ($GameRepository) {
    $game = (Resolve-Path -LiteralPath $GameRepository).Path
    $vendor = Join-Path $game 'code/modules/netdm/netdm_bridge.dm'
    if (-not (Test-Path -LiteralPath $vendor)) { throw "The game bridge is missing: $vendor" }
    $targets.Add([pscustomobject]@{
            Path     = Join-Path $game 'code/modules/netdm/netdm_bridge_ops.g.dm'
            Relative = 'code/modules/netdm/netdm_bridge_ops.g.dm'
            Content  = New-DmOperations 'molot'
        })
    $targets.Add([pscustomobject]@{
            Path     = Join-Path $game 'code/modules/netdm/netdm_ipc_version.g.dm'
            Relative = 'code/modules/netdm/netdm_ipc_version.g.dm'
            Content  = New-DmVersion 'molot'
        })
}

if ($Check) {
    $drift = [Collections.Generic.List[string]]::new()
    foreach ($target in $targets) {
        if (-not (Test-Path -LiteralPath $target.Path)) {
            $drift.Add("missing: $($target.Relative)")
            continue
        }
        if ((Get-NormalizedText $target.Path) -ne $target.Content) {
            $drift.Add("stale: $($target.Relative)")
        }
    }
    if ($drift.Count) {
        Write-Host 'IPC_CONTRACT_GEN_FAILED'
        $drift | ForEach-Object { Write-Host "  - $_" }
        throw "Generated IPC contract files are not current ($($drift.Count) file(s)); run pwsh -File scripts/gen-ipc-contract.ps1"
    }
    Write-Host ("IPC_CONTRACT_GEN_OK files={0}" -f $targets.Count)
    return
}

foreach ($target in $targets) {
    $directory = [IO.Path]::GetDirectoryName($target.Path)
    if (-not (Test-Path -LiteralPath $directory)) {
        $null = [IO.Directory]::CreateDirectory($directory)
    }
    [IO.File]::WriteAllText($target.Path, $target.Content, $utf8)
    Write-Host "wrote $($target.Relative)"
}
$dm2host = @($contract.operations | Where-Object { $_.direction -eq 'dm2host' }).Count
$host2dm = @($contract.operations | Where-Object { $_.direction -eq 'host2dm' }).Count
Write-Host ("IPC_CONTRACT_GENERATED files={0} dm2host={1} host2dm={2}" -f $targets.Count, $dm2host, $host2dm)
