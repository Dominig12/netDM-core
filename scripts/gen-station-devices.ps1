param(
    # Second checkout. When given, the generated game copies are checked/updated too.
    [string] $GameRepository,
    # Verify without writing: exit 1 on drift (CI and `check-all`).
    [switch] $Check
)
# One catalog generates C# schemas, DM declarations and TGUI labels.
# Add the DM handler in the game and declare its contract in the catalog. Usage:
#   pwsh -File scripts/gen-station-devices.ps1
#   pwsh -File scripts/gen-station-devices.ps1 -GameRepository C:\path\to\MOLOT-BlueMoon-Station
#   pwsh -File scripts/gen-station-devices.ps1 -Check -GameRepository C:\path\to\MOLOT-BlueMoon-Station
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$configPath = Join-Path $root 'contracts/station-devices.json'
$config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
$command = [string] $config.command
$requestSchema = [string] $config.requestSchema
$families = @($config.families)
if ($families.Count -eq 0) { throw 'station-devices.json has no families.' }

function Assert-CatalogProperties($Declaration, [string[]] $Allowed) {
    foreach ($property in $Declaration.PSObject.Properties.Name) {
        if ($property -cnotin $Allowed) { throw "Unknown catalog property '$property'. Define behavior in DM." }
    }
}

Assert-CatalogProperties $config @('command', 'requestSchema', 'families', 'actions', 'reasons')
foreach ($family in $families) {
    Assert-CatalogProperties $family @('key', 'serviceType', 'schema', 'label', 'fields')
    if ($family.key -cnotmatch '^[a-z][a-z0-9_]*$') { throw "Invalid diagnostic key '$($family.key)'." }
}
foreach ($action in @($config.actions)) {
    Assert-CatalogProperties $action @('key', 'serviceType', 'command', 'label', 'kind', 'requiredAccess', 'oneOfAccess', 'args', 'result')
    if ($action.key -cnotmatch '^[a-z][a-z0-9_]*$' -or $action.command -cnotmatch '^[a-z][a-z0-9_]*$') {
        throw "Invalid action key '$($action.key)/$($action.command)'."
    }
}

function Write-Target([string] $Path, [string] $Expected) {
    $current = ''
    if (Test-Path -LiteralPath $Path) {
        $current = [IO.File]::ReadAllText($Path).Replace("
", "`n")
    }
    if ([string]::Equals($current, $Expected, [StringComparison]::Ordinal)) {
        return 0
    }
    if ($Check) {
        throw "Drift: $Path differs from contracts/station-devices.json. Run scripts/gen-station-devices.ps1 (with -GameRepository)."
    }
    [IO.File]::WriteAllText($Path, $Expected, [Text.UTF8Encoding]::new($false))
    Write-Host "generated $Path"
    return 1
}

function CsString([string] $Value) {
    return [System.Text.Json.JsonSerializer]::Serialize[string]($Value)
}

function DmString([string] $Value) {
    if ($Value -cnotmatch '^[a-z][a-z0-9._-]*$') { throw "Invalid service or command name '$Value'." }
    return '"' + $Value + '"'
}

function TsString([string] $Value) {
    return "'" + ($Value -replace '\\', '\\\\' -replace "'", "\\'") + "'"
}

function CsType([string] $Type) {
    switch ($Type) {
        'integer' { return 'SchemaFieldType.Integer' }
        'number' { return 'SchemaFieldType.Number' }
        'boolean' { return 'SchemaFieldType.Boolean' }
        'enum' { return 'SchemaFieldType.Enum' }
        default { throw "Unknown field type '$Type'." }
    }
}

function CsField($Field) {
    Assert-CatalogProperties $Field @('name', 'type', 'required', 'min', 'max', 'values', 'label')
    $parts = @((CsString ([string] $Field.name)), (CsType ([string] $Field.type)), $(if ($Field.required) { 'true' } else { 'false' }))
    if ($null -ne $Field.min -and [string] $Field.type -in @('integer', 'number')) { $parts += ("Min: " + [string] $Field.min) }
    if ($null -ne $Field.max -and [string] $Field.type -in @('integer', 'number')) { $parts += ("Max: " + [string] $Field.max) }
    if ([string] $Field.type -eq 'enum') {
        $values = @($Field.values | ForEach-Object { CsString ([string] $_) })
        $parts += ('Values: [' + ($values -join ', ') + ']')
    }
    return 'new SchemaField(' + ($parts -join ', ') + ')'
}

# ---- C# contract module ------------------------------------------------------------------------

$cs = @()
$cs += '// GENERATED from contracts/station-devices.json by scripts/gen-station-devices.ps1. Do not edit.'
$cs += 'using NetDM.Services;'
$cs += ''
$cs += 'namespace NetRun.Content;'
$cs += ''
$cs += '/// <summary>Typed, transient, DM-handled reads declared by the station device catalog.</summary>'
$cs += 'public sealed class StationDeviceContracts : IServiceContractModule'
$cs += '{'
$cs += '    public void Register(SchemaRegistry registry)'
$cs += '    {'
$cs += '        var request = ' + (CsString $requestSchema) + ';'
$cs += '        registry.Register(new SchemaDefinition(request, 1, 0,'
$cs += '            [new SchemaField("reason", SchemaFieldType.Enum, false, Values: ["inspect"])],'
$cs += '            new Dictionary<string, IReadOnlyList<string>> { ["full"] = ["reason"] }, MaxPayloadBytes: 32));'
foreach ($family in $families) {
    $schema = [string] $family.schema
    $service = [string] $family.serviceType
    $fields = @($family.fields)
    $names = @($fields | ForEach-Object { CsString ([string] $_.name) })
    $cs += ''
    $cs += '        registry.Register(new SchemaDefinition(' + (CsString $schema) + ', 1, 0,'
    $cs += '        ['
    for ($i = 0; $i -lt $fields.Count; $i++) {
        $suffix = $(if ($i -lt $fields.Count - 1) { ',' } else { '' })
        $cs += '            ' + (CsField $fields[$i]) + $suffix
    }
    $cs += '        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = [' + ($names -join ', ') + '] },'
    $cs += '            MaxPayloadBytes: 512));'
    $cs += '        registry.RegisterCommand(' + (CsString $service) + ', ' + (CsString $command) +
        ', request, 1, ' + (CsString $schema) + ', 1, transient: true, shellReadableResult: true);'
}
foreach ($action in @($config.actions)) {
    $service = [string] $action.serviceType
    $commandName = [string] $action.command
    $schema = $service + '.' + $commandName + '_state'
    $args = @($action.args)
    $results = @($action.result)
    $argNames = @($args | ForEach-Object { CsString ([string] $_.name) })
    $resultNames = @($results | ForEach-Object { CsString ([string] $_.name) })
    $cs += ''
    if ($args.Count -gt 0) {
        $cs += '        registry.Register(new SchemaDefinition(' + (CsString ($service + '.' + $commandName + '_request')) + ', 1, 0,'
        $cs += '        ['
        for ($i = 0; $i -lt $args.Count; $i++) {
            $suffix = $(if ($i -lt $args.Count - 1) { ',' } else { '' })
            $cs += '            ' + (CsField $args[$i]) + $suffix
        }
        $cs += '        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = [' + ($argNames -join ', ') + '] },'
        $cs += '            MaxPayloadBytes: 256));'
        $argumentSchema = $service + '.' + $commandName + '_request'
    } else {
        $argumentSchema = $requestSchema
    }
    $cs += '        registry.Register(new SchemaDefinition(' + (CsString $schema) + ', 1, 0,'
    $cs += '        ['
    for ($i = 0; $i -lt $results.Count; $i++) {
        $suffix = $(if ($i -lt $results.Count - 1) { ',' } else { '' })
        $cs += '            ' + (CsField $results[$i]) + $suffix
    }
    $cs += '        ], new Dictionary<string, IReadOnlyList<string>> { ["full"] = [' + ($resultNames -join ', ') + '] },'
    $cs += '            MaxPayloadBytes: 512));'
    $cs += '        registry.RegisterCommand(' + (CsString $service) + ', ' + (CsString $commandName) + ', ' +
        (CsString $argumentSchema) + ', 1, ' + (CsString $schema) + ', 1, transient: true, shellReadableResult: true);'
}
$cs += '    }'
$cs += '}'
$csPath = Join-Path $root 'src/NetRun.Content/Diagnostics/StationDeviceContracts.g.cs'
$changed = Write-Target $csPath (($cs -join "`n") + "`n")

# DM declarations

$dm = @()
$dm += '// GENERATED from contracts/station-devices.json by scripts/gen-station-devices.ps1. Do not edit.'
$dm += '// Station command access declarations.'
$dm += ''
$dm += '/proc/netdm_station_action_access(service, command)'
$dm += '	var/static/list/access = list('
foreach ($action in @($config.actions)) {
    [void] (DmString ([string] $action.serviceType))
    [void] (DmString ([string] $action.command))
    $entries = foreach ($policy in @(
        @{ Key = 'requiredAccess'; Field = 'required' },
        @{ Key = 'oneOfAccess'; Field = 'one_of' }
    )) {
        $declared = $action.PSObject.Properties[$policy.Key]
        if ($null -eq $declared) { continue }
        $codes = @($declared.Value)
        if ($codes.Count -eq 0 -or ($codes | Where-Object { $_ -cnotmatch '^ACCESS_[A-Z0-9_]+$' })) {
            throw "Action $($action.command) has invalid $($policy.Key)."
        }
        (DmString $policy.Field) + ' = list(' + ($codes -join ', ') + ')'
    }
    $dm += '		"' + $action.serviceType + '/' + $action.command + '" = list(' + ($entries -join ', ') + '),'
}
$dm += '	)'
$dm += '	return access["[service]/[command]"]'
if ($GameRepository) {
    $gameRoot = (Resolve-Path -LiteralPath $GameRepository).Path
    $dmPath = Join-Path $gameRoot 'code/modules/netdm/station_device_actions.g.dm'
    $changed += Write-Target $dmPath (($dm -join "`n") + "`n")

    # ---- TGUI labels ---------------------------------------------------------------------------

    # Labels are scoped by service type: 'enabled' means a different thing on a relay and on a
    # receiver. An ordered map keeps the last explicit definition and never emits duplicate keys.
    $labelMap = [ordered] @{}
    foreach ($family in $families) {
        $service = [string] $family.serviceType
        if (-not $labelMap.Contains($service)) { $labelMap[$service] = [ordered] @{} }
        foreach ($field in @($family.fields)) {
            if ($field.label) { $labelMap[$service][[string] $field.name] = [string] $field.label }
        }
    }
    foreach ($action in @($config.actions)) {
        $service = [string] $action.serviceType
        if (-not $labelMap.Contains($service)) { $labelMap[$service] = [ordered] @{} }
        foreach ($field in @($action.result)) {
            if ($field.label) { $labelMap[$service][[string] $field.name] = [string] $field.label }
        }
    }
    $ts = @()
    $ts += '// GENERATED from contracts/station-devices.json by scripts/gen-station-devices.ps1. Do not edit.'
    $ts += 'export const stationDeviceLabels: Readonly<Partial<Record<string, Partial<Record<string, string>>>>> = {'
    foreach ($service in $labelMap.Keys) {
        $ts += '  ' + (TsString ([string] $service)) + ': {'
        foreach ($field in $labelMap[$service].Keys) {
            $ts += '    ' + (TsString ([string] $field)) + ': ' + (TsString ([string] $labelMap[$service][$field])) + ','
        }
        $ts += '  },'
    }
    $ts += '};'
    $ts += ''
    $ts += 'export const stationDeviceReasons: Partial<Record<string, string>> = {'
    $seenReasons = [Collections.Generic.HashSet[string]]::new()
    foreach ($reason in $config.reasons.PSObject.Properties) {
        if ($seenReasons.Add([string] $reason.Name)) {
            $ts += '  ' + (TsString ([string] $reason.Name)) + ': ' + (TsString ([string] $reason.Value)) + ','
        }
    }
    $ts += '};'
    $ts += ''
    $services = @($families | ForEach-Object { TsString ([string] $_.serviceType) })
    $ts += 'export const stationDeviceCommand: string = ' + (TsString $command) + ';'
    $ts += 'export const stationDeviceServices: ReadonlySet<string> = new Set([' + ($services -join ', ') + ']);'
    $ts += 'export const stationServiceLabels: Partial<Record<string, string>> = {'
    $seenServices = [Collections.Generic.HashSet[string]]::new()
    foreach ($family in $families) {
        $service = [string] $family.serviceType
        if ($seenServices.Add($service) -and $family.label) {
            $ts += '  ' + (TsString $service) + ': ' + (TsString ([string] $family.label)) + ','
        }
    }
    foreach ($action in @($config.actions)) {
        $service = [string] $action.serviceType
        if ($seenServices.Add($service)) {
            $source = $families | Where-Object { $_.serviceType -eq $service } | Select-Object -First 1
            if ($source?.label) { $ts += '  ' + (TsString $service) + ': ' + (TsString ([string] $source.label)) + ',' }
        }
    }
    $ts += '};'
    $controls = @($config.actions | Where-Object { $_.kind -eq 'control' } | ForEach-Object {
        TsString ("$($_.serviceType)/$($_.command)")
    })
    $ts += 'export const stationControlCommands: ReadonlySet<string> = new Set([' + ($controls -join ', ') + ']);'
    $ts += 'export const stationActionLabels: Partial<Record<string, string>> = {'
    $seenActions = [Collections.Generic.HashSet[string]]::new()
    foreach ($action in @($config.actions)) {
        if ($seenActions.Add([string] $action.command)) {
            $ts += '  ' + (TsString ([string] $action.command)) + ': ' + (TsString ([string] $action.label)) + ','
        }
    }
    $ts += '};'
    $tsPath = Join-Path $gameRoot 'tgui/packages/tgui/interfaces/station-device-labels.g.ts'
    $changed += Write-Target $tsPath (($ts -join "`n") + "`n")
}

if ($Check) {
    Write-Host "STATION_DEVICES_GEN_OK families=$($families.Count)"
}
elseif ($changed -eq 0) {
    Write-Host "STATION_DEVICES_GEN_UNCHANGED families=$($families.Count)"
}
