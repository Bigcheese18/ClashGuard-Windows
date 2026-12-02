# STUN Binding requests (RFC 5389) over UDP: what public address a STUN server sees.
# Only defines functions. acceptance.ps1 dot-sources it for test 12 (UDP / WebRTC);
# app\test.ps1 checks the parser against the sample responses of RFC 5769.
# A browser's WebRTC asks STUN servers exactly like this, so the address a server
# reports here is the address WebRTC would hand to a web page.

$script:StunCookie = [byte[]](0x21, 0x12, 0xA4, 0x42)

function New-StunRequest([byte[]]$Txn) {
    $b = New-Object byte[] 20
    $b[1] = 1 # Binding Request, no attributes
    [Array]::Copy($script:StunCookie, 0, $b, 4, 4)
    [Array]::Copy($Txn, 0, $b, 8, 12)
    return , $b
}

# The mapped address of a Binding Success Response for transaction $Txn; '' when
# $Data is not one. XOR-MAPPED-ADDRESS wins over the plain MAPPED-ADDRESS.
function Read-StunMapped([byte[]]$Data, [byte[]]$Txn) {
    if (-not $Data -or $Data.Length -lt 20 -or $Data[0] -ne 1 -or $Data[1] -ne 1) { return '' }
    for ($i = 0; $i -lt 4; $i++) { if ($Data[4 + $i] -ne $script:StunCookie[$i]) { return '' } }
    for ($i = 0; $i -lt 12; $i++) { if ($Data[8 + $i] -ne $Txn[$i]) { return '' } }
    $mask = [byte[]]($script:StunCookie + $Txn)
    $end = [Math]::Min($Data.Length, 20 + $Data[2] * 256 + $Data[3])
    $p = 20
    $plain = ''
    while ($p + 4 -le $end) {
        $type = $Data[$p] * 256 + $Data[$p + 1]
        $len = $Data[$p + 2] * 256 + $Data[$p + 3]
        $v = $p + 4
        if ($v + $len -gt $end) { break }
        if (($type -eq 0x20 -or $type -eq 0x01) -and $len -ge 8) {
            $n = switch ($Data[$v + 1]) { 1 { 4 } 2 { 16 } default { 0 } }
            if ($n -gt 0 -and $len -ge 4 + $n) {
                $ip = New-Object byte[] $n
                for ($k = 0; $k -lt $n; $k++) {
                    $ip[$k] = if ($type -eq 0x20) { $Data[$v + 4 + $k] -bxor $mask[$k] } else { $Data[$v + 4 + $k] }
                }
                $s = (New-Object System.Net.IPAddress (, $ip)).ToString()
                if ($type -eq 0x20) { return $s }
                if (-not $plain) { $plain = $s }
            }
        }
        $p = $v + (($len + 3) -band -4)
    }
    return $plain
}

# One Binding request. -Server 'host:port' resolves through the system resolver (under
# the TUN: a fake-ip, as a browser would get); -Address skips that. -Bind / -IfIndex
# pin the socket to a network adapter (IP_UNICAST_IF), the way a program would try to
# get around the TUN. Mapped: the address the server saw, '' when there was no answer;
# Error then says why (timeout, refused, AccessDenied, ...).
function Invoke-StunQuery {
    param(
        [string]$Server,
        [System.Net.IPAddress]$Address,
        [int]$Port,
        [System.Net.IPAddress]$Bind,
        [int]$IfIndex = 0,
        [int]$TimeoutMs = 2500
    )
    $r = [pscustomobject]@{ Server = $Server; Mapped = ''; Error = '' }
    try {
        if (-not $Address) {
            $i = $Server.LastIndexOf(':')
            $Port = [int]$Server.Substring($i + 1)
            $Address = @([System.Net.Dns]::GetHostAddresses($Server.Substring(0, $i)) |
                Where-Object { $_.AddressFamily -eq [System.Net.Sockets.AddressFamily]::InterNetwork })[0]
            if (-not $Address) { $r.Error = 'no-address'; return $r }
        }
        if (-not $Server) { $r.Server = $Address.ToString() + ':' + $Port }
        $s = New-Object System.Net.Sockets.Socket($Address.AddressFamily, [System.Net.Sockets.SocketType]::Dgram, [System.Net.Sockets.ProtocolType]::Udp)
        try {
            $s.ReceiveTimeout = $TimeoutMs
            if ($IfIndex -gt 0) {
                # IP_UNICAST_IF = 31; IPv4 wants the index in network byte order.
                $opt = [BitConverter]::GetBytes([System.Net.IPAddress]::HostToNetworkOrder([int]$IfIndex))
                $name = [Enum]::ToObject([System.Net.Sockets.SocketOptionName], 31)
                $s.SetSocketOption([System.Net.Sockets.SocketOptionLevel]::IP, $name, $opt)
            }
            if ($Bind) { $s.Bind((New-Object System.Net.IPEndPoint($Bind, 0))) }
            $txn = New-Object byte[] 12
            (New-Object System.Random).NextBytes($txn)
            [void]$s.SendTo((New-StunRequest $txn), (New-Object System.Net.IPEndPoint($Address, $Port)))
            $buf = New-Object byte[] 2048
            $deadline = (Get-Date).AddMilliseconds($TimeoutMs)
            while ($true) {
                $n = $s.Receive($buf)
                $d = New-Object byte[] $n
                [Array]::Copy($buf, $d, $n)
                $m = Read-StunMapped $d $txn
                if ($m) { $r.Mapped = $m; break }
                if ((Get-Date) -ge $deadline) { $r.Error = 'timeout'; break }
            }
        } finally { $s.Close() }
    } catch {
        $e = $_.Exception.GetBaseException()
        if ($e -is [System.Net.Sockets.SocketException]) {
            $r.Error = switch ($e.SocketErrorCode) {
                'TimedOut' { 'timeout' }
                'ConnectionReset' { 'refused' } # ICMP port unreachable
                default { [string]$e.SocketErrorCode }
            }
        } else { $r.Error = $e.GetType().Name }
    }
    return $r
}
