param([string] $HostDll = 'src/NetDM.Host/bin/Release/net10.0/NetDM.Host.dll')
$ErrorActionPreference = 'Stop'
$work = [IO.Directory]::CreateTempSubdirectory('netdm-host-ipc-').FullName
$pipe = 'netdm-test-' + [guid]::NewGuid().ToString('N')
$socketPath = Join-Path $work 'core.sock'
if (-not $IsWindows) {
    [IO.File]::SetUnixFileMode($work,
        [IO.UnixFileMode]::UserRead -bor [IO.UnixFileMode]::UserWrite -bor [IO.UnixFileMode]::UserExecute)
}
$probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$probe.Start(); $httpPort = $probe.LocalEndpoint.Port; $probe.Stop()
$hostPath = (Resolve-Path -LiteralPath $HostDll).Path
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source

function Start-Host([string] $PipeName, [int] $HttpPort) {
    $info = [Diagnostics.ProcessStartInfo]::new($dotnet)
    $info.ArgumentList.Add($hostPath)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    if ($IsWindows) {
        $info.Environment['NETDM_PIPE_NAME'] = $PipeName
    }
    else {
        $info.Environment['NETDM_SOCKET_PATH'] = $socketPath
    }
    $info.Environment['NetDM__HttpPort'] = "$HttpPort"
    $info.Environment['Logging__LogLevel__Default'] = 'Error'
    $info.Environment['NetDM__Authority__MaxPendingRequests'] = '64'
    $info.Environment['NetDM__Authority__MaxEvents'] = '256'
    return [Diagnostics.Process]::Start($info)
}

function Stop-Host($Process) {
    if ($null -eq $Process) { return }
    if (-not $Process.HasExited) {
        $Process.Kill($true)
        $Process.WaitForExit()
    }
    $Process.Dispose()
}

function Connect-Pipe([string] $PipeName) {
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    while ([DateTime]::UtcNow -lt $deadline) {
        if (-not $IsWindows) {
            $socket = [Net.Sockets.Socket]::new([Net.Sockets.AddressFamily]::Unix,
                [Net.Sockets.SocketType]::Stream, [Net.Sockets.ProtocolType]::Unspecified)
            try {
                $socket.Connect([Net.Sockets.UnixDomainSocketEndPoint]::new($socketPath))
                return [Net.Sockets.NetworkStream]::new($socket, $true)
            }
            catch {
                $socket.Dispose()
                Start-Sleep -Milliseconds 50
                continue
            }
        }
        $pipeClient = [IO.Pipes.NamedPipeClientStream]::new('.', $PipeName, 'InOut', 'Asynchronous')
        try {
            $pipeClient.Connect(200)
            return $pipeClient
        }
        catch {
            $pipeClient.Dispose()
            Start-Sleep -Milliseconds 50
        }
    }
    throw "Host pipe '$PipeName' did not open."
}

function Send-Frame($Stream, [hashtable] $Fields) {
    $body = [Text.Encoding]::UTF8.GetBytes(($Fields | ConvertTo-Json -Depth 12 -Compress))
    $header = [BitConverter]::GetBytes([Net.IPAddress]::HostToNetworkOrder($body.Length))
    $Stream.Write($header, 0, $header.Length)
    $Stream.Write($body, 0, $body.Length)
    $Stream.Flush()
}

function Read-Frame($Stream) {
    $deadline = [Threading.CancellationTokenSource]::new(8000)
    try {
        $header = [byte[]]::new(4)
        [void]$Stream.ReadExactlyAsync($header, 0, 4, $deadline.Token).AsTask().GetAwaiter().GetResult()
        $length = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($header, 0))
        if ($length -lt 1 -or $length -gt 1048576) { throw "Invalid response size $length" }
        $body = [byte[]]::new($length)
        [void]$Stream.ReadExactlyAsync($body, 0, $length, $deadline.Token).AsTask().GetAwaiter().GetResult()
        return [Text.Encoding]::UTF8.GetString($body) | ConvertFrom-Json -AsHashtable
    }
    finally { $deadline.Dispose() }
}

function Assert-True($Condition, [string] $Context) {
    if (-not $Condition) { throw "Failed: $Context" }
}

$hostProcess = $null
$probeClient = $null
$v2 = $null
$events = [Collections.Generic.List[object]]::new()
$sequence = [uint64]0
$frameId = 0

function Send-V2([string] $Operation, $Payload, [string] $CorrelationId = $null) {
    $script:sequence++
    $script:frameId++
    $fields = @{
        id = "test-$($script:frameId)"
        protocol = 'netdm-ipc'
        version = 2
        hostEpoch = $script:session.hostEpoch
        roundEpoch = $script:session.roundEpoch
        sessionId = $script:session.sessionId
        sequence = "$($script:sequence)"
        operation = $Operation
        payload = $Payload
    }
    if ($CorrelationId) { $fields.correlationId = $CorrelationId }
    Send-Frame $script:v2 $fields
    $ack = Receive-UntilAck $fields.id
    Assert-True ($ack.sequence -eq "$($script:sequence)" -and
        $ack.nextSequence -eq "$($script:sequence + 1)") "ACK sequence fence for $Operation"
    return $ack
}

function Receive-UntilAck([string] $Id) {
    while ($true) {
        $message = Read-Frame $script:v2
        if ($message.kind -eq 'event') {
            $script:events.Add($message)
            continue
        }
        if ($message.id -eq $Id) { return $message }
    }
}

function Wait-Event([string] $Operation, [string] $CorrelationId = $null) {
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    while ([DateTime]::UtcNow -lt $deadline) {
        $found = @($script:events | Where-Object {
            $_.operation -eq $Operation -and (-not $CorrelationId -or $_.correlationId -eq $CorrelationId)
        })
        if ($found.Count -gt 0) {
            $event = $found[0]
            $script:events.Remove($event)
            return $event
        }
        $message = Read-Frame $script:v2
        if ($message.kind -eq 'event') { $script:events.Add($message) }
    }
    throw "Timed out waiting for event $Operation."
}

function Authority-Metrics([int] $Port) {
    return Invoke-RestMethod "http://127.0.0.1:$Port/api/network/authority" -TimeoutSec 5
}

try {
    $hostProcess = Start-Host $pipe $httpPort

    # Only protocol 2.0 is accepted; a legacy hello is rejected explicitly.
    $probeClient = Connect-Pipe $pipe
    Send-Frame $probeClient @{
        id = 'legacy-1'; op = 'hello'; protocolMajor = 1; protocolMinor = 2
        serverId = 'legacy-smoke'; roundEpoch = '7'
    }
    $rejectedProtocol = Read-Frame $probeClient
    Assert-True (-not $rejectedProtocol.ok -and $rejectedProtocol.error -eq 'unsupported_protocol') 'legacy protocol rejected'
    $probeClient.Close(); $probeClient.Dispose(); $probeClient = $null
    Start-Sleep -Milliseconds 150

    # Generic v2 session.
    $v2 = Connect-Pipe $pipe
    Send-Frame $v2 @{
        id = 'hello-v2'; op = 'hello'; protocolMajor = 2; protocolMinor = 0
        serverId = 'v2-smoke'; roundEpoch = '7'; capabilities = @('netdm-v2')
    }
    $welcome = Read-Frame $v2
    Assert-True ($welcome.ok -and $welcome.session.protocolMajor -eq 2 -and
        $welcome.hostEpoch -and $welcome.sessionId -and $welcome.ownerFence -and
        ($welcome.session.capabilities -contains 'generic_services') -and
        ($welcome.session.capabilities -contains 'staged_snapshot')) 'v2 negotiate'
    $script:session = @{
        hostEpoch = $welcome.hostEpoch
        roundEpoch = $welcome.roundEpoch
        sessionId = $welcome.sessionId
    }
    $probeClient = Connect-Pipe $pipe
    Send-Frame $probeClient @{
        id = 'owner-busy'; op = 'hello'; protocolMajor = 2; protocolMinor = 0
        serverId = 'v2-second'; roundEpoch = '7'
    }
    $busy = Read-Frame $probeClient
    Assert-True (-not $busy.ok -and $busy.error -eq 'owner_busy') 'single writer session admission'
    $probeClient.Close(); $probeClient.Dispose(); $probeClient = $null

    $reply = Send-V2 'node.register' @{ nodeId = '1'; generation = '1' }
    Assert-True ($reply.ok -and $reply.result.status -eq 'ok') ("register node A: " + ($reply | ConvertTo-Json -Compress -Depth 8))
    $reply = Send-V2 'node.register' @{ nodeId = '2'; generation = '1' }
    Assert-True ($reply.ok -and $reply.result.status -eq 'ok') 'register node B'
    $reply = Send-V2 'topology.add_link' @{
        linkId = '1'; source = '1'; destination = '2'; cost = 1
        baseLatencyTicks = 1; bytesPerTick = 64; queueCapacityBytes = 4096; generation = '1'
    }
    Assert-True $reply.ok 'forward link'
    $reply = Send-V2 'topology.add_link' @{
        linkId = '2'; source = '2'; destination = '1'; cost = 1
        baseLatencyTicks = 1; bytesPerTick = 64; queueCapacityBytes = 4096; generation = '1'
    }
    Assert-True $reply.ok 'reverse link'
    $reply = Send-V2 'service.register' @{
        serviceId = '1'; owner = '2'; nodeGeneration = '1'; name = 'smoke.service';
        version = '1.0'; endpoints = @('get'); generation = '1'
    }
    Assert-True ($reply.ok -and $reply.result.status -eq 'ok') 'register generic service'
    $reply = Send-V2 'service.request' @{
        source = '1'; sourceGeneration = '1'; service = 'smoke.service'; owner = '2'
        endpoint = 'get'; payload = @{ sample = 42 }; ttl = 8; timeoutTicks = 80
    } 'req-1'
    Assert-True ($reply.ok -and $reply.result.correlationId -eq 'req-1' -and
        $reply.result.requestId) 'service.request Host ACK (not completion)'

    $reply = Send-V2 'clock.advance' @{ tick = '10' }
    Assert-True $reply.ok 'clock advance to handler'
    $invoke = Wait-Event 'handler.invoke' 'req-1'
    Assert-True ($invoke.payload.nodeId -eq '2' -and $invoke.payload.endpoint -eq 'get' -and
        $invoke.payload.body.sample -eq 42) 'handler.invoke event'

    $requestId = $invoke.payload.requestId
    $reply = Send-V2 'handler.response' @{
        requestId = $requestId; correlationId = 'req-1'; nodeId = '2'; nodeGeneration = '1';
        applied = $true; payload = @{ ok = $true; serial = 1 }
    } 'req-1'
    Assert-True ($reply.ok -and $reply.result.state -eq 'returning') 'handler.response Host ACK'
    $reply = Send-V2 'clock.advance' @{ tick = '30' }
    Assert-True $reply.ok 'clock advance for reverse delivery'
    $completed = Wait-Event 'request.completed' 'req-1'
    Assert-True ($completed.payload.state -eq 'completed' -and
        $completed.payload.outcome -eq 'applied' -and
        $completed.payload.failure -eq 'none' -and
        $completed.payload.body.ok -eq $true) 'independent reverse delivery completion'

    # Sequence and epoch fences.
    $bad = @{
        id = 'bad-seq'; protocol = 'netdm-ipc'; version = 2
        hostEpoch = $script:session.hostEpoch; roundEpoch = $script:session.roundEpoch
        sessionId = $script:session.sessionId; sequence = '1'; operation = 'ping'; payload = @{}
    }
    Send-Frame $v2 $bad
    $rejected = Read-Frame $v2
    Assert-True (-not $rejected.ok -and $rejected.error -eq 'sequence_mismatch') 'duplicate sequence fenced'

    # Atomic staged snapshot: invalid commit leaves the published network intact.
    $before = Authority-Metrics $httpPort
    $reply = Send-V2 'snapshot.begin' @{ snapshotId = 'bad' }
    Assert-True $reply.ok 'begin invalid snapshot'
    $reply = Send-V2 'snapshot.item' @{ snapshotId = 'bad'; kind = 'link'; item = @{
        linkId = '9'; source = '1'; destination = '99'; cost = 1
        baseLatencyTicks = 1; bytesPerTick = 32; queueCapacityBytes = 128; generation = '1' } }
    Assert-True $reply.ok 'stage invalid snapshot item'
    $reply = Send-V2 'snapshot.commit' @{ snapshotId = 'bad' }
    Assert-True (-not $reply.ok) 'invalid snapshot must not commit'
    $afterBad = Authority-Metrics $httpPort
    Assert-True ($afterBad.nodes -eq $before.nodes -and
        $afterBad.topologyVersion.value -eq $before.topologyVersion.value) 'failed commit preserves state'

    $reply = Send-V2 'snapshot.begin' @{ snapshotId = 'good' }
    Assert-True $reply.ok 'begin good snapshot'
    foreach ($item in @(
        @{ snapshotId = 'good'; kind = 'node'; item = @{ nodeId = '7'; generation = '3' } },
        @{ snapshotId = 'good'; kind = 'node'; item = @{ nodeId = '8'; generation = '3' } },
        @{ snapshotId = 'good'; kind = 'link'; item = @{
            linkId = '10'; source = '7'; destination = '8'; cost = 2
            baseLatencyTicks = 1; bytesPerTick = 32; queueCapacityBytes = 1024; generation = '1' } },
        @{ snapshotId = 'good'; kind = 'service'; item = @{
            serviceId = '10'; owner = '8'; ownerNodeGeneration = '3'; name = 'replacement';
            version = '1'; endpoints = @('run'); generation = '4' } }
    )) {
        $reply = Send-V2 'snapshot.item' $item
        Assert-True $reply.ok 'stage snapshot item'
    }
    $reply = Send-V2 'snapshot.commit' @{ snapshotId = 'good' }
    Assert-True ($reply.ok -and $reply.result.nodes -eq 2) 'valid snapshot commits atomically'
    $afterGood = Authority-Metrics $httpPort
    Assert-True ($afterGood.nodes -eq 2 -and $afterGood.services -eq 1 -and
        $afterGood.topologyVersion.value -gt $afterBad.topologyVersion.value) 'snapshot published'

    $script:sequence++
    $script:frameId++
    $batchId = "batch-$($script:frameId)"
    Send-Frame $v2 @{
        id = $batchId; protocol = 'netdm-ipc'; version = 2
        hostEpoch = $script:session.hostEpoch; roundEpoch = $script:session.roundEpoch
        sessionId = $script:session.sessionId; sequence = "$($script:sequence)"
        batch = @(
            @{ operation = 'ping'; payload = @{} },
            @{ operation = 'clock.advance'; payload = @{ tick = '40' } }
        )
    }
    $batchReply = Receive-UntilAck $batchId
    Assert-True ($batchReply.ok -and @($batchReply.result).Count -eq 2 -and
        @($batchReply.result)[0].ok -and @($batchReply.result)[1].ok -and
        @($batchReply.result)[1].result.gameTick -eq 40 -and
        $batchReply.sequence -eq "$($script:sequence)" -and
        $batchReply.nextSequence -eq "$($script:sequence + 1)") 'bounded batch execution'

    $reply = Send-V2 'unknown.operation' @{}
    Assert-True (-not $reply.ok -and $reply.error -eq 'unknown_operation') 'unknown operation rejected'
    $reply = Send-V2 'cancel.request' @{ requestId = '999999' }
    Assert-True (-not $reply.ok -and $reply.error -eq 'unknown_request') 'unknown request cancellation rejected'

    $reply = Send-V2 'reconcile' @{}
    Assert-True ($reply.ok -and @($reply.result.requests).Count -ge 1) 'reconcile returns retained requests'
    $firstEpoch = $script:session.hostEpoch
    $v2.Close(); $v2.Dispose(); $v2 = $null
    Stop-Host $hostProcess; $hostProcess = $null

    # A new Host process lifetime presents a new HostEpoch.
    Start-Sleep -Milliseconds 150
    $hostProcess = Start-Host $pipe $httpPort
    $v2 = Connect-Pipe $pipe
    Send-Frame $v2 @{
        id = 'hello-restart'; op = 'hello'; protocolMajor = 2; protocolMinor = 0
        serverId = 'v2-restart'; roundEpoch = '8'; capabilities = @('netdm-v2')
    }
    $restarted = Read-Frame $v2
    Assert-True ($restarted.ok -and $restarted.hostEpoch -ne $firstEpoch) 'new Host process has new epoch'
    $networkReady = Invoke-RestMethod "http://127.0.0.1:$httpPort/api/readiness/network" -TimeoutSec 5
    Assert-True $networkReady.ready 'network readiness after v2 session handshake'

    Write-Host 'NETDM_HOST_V2_IPC_PASS'
}
finally {
    if ($probeClient) { $probeClient.Dispose() }
    if ($v2) { $v2.Dispose() }
    Stop-Host $hostProcess
    Write-Host "Host IPC artifacts: $work"
}
