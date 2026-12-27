# BatteryCare - Xiaomi/Redmi MIFS (MiCommonInterface) read-only probe
# Must run elevated. Only GET (0xFA) operations are sent; no firmware state is changed.
$ErrorActionPreference = 'Stop'
$OutDir = Join-Path $env:TEMP 'batterycare-probe'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$JsonPath = Join-Path $OutDir 'probe-result.json'
$ReportPath = Join-Path $OutDir 'probe-report.txt'

$log = New-Object System.Collections.Generic.List[string]
Set-Content -Path $ReportPath -Value ("PROBE START " + (Get-Date).ToString('o')) -Encoding UTF8
function W([string]$s) { $log.Add($s); Add-Content -Path $ReportPath -Value $s -Encoding UTF8 }

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($id)
$isAdmin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
W ("USER: " + $id.Name + "  ADMIN: " + $isAdmin)
if (-not $isAdmin) { W "ERROR: administrator required"; exit 2 }

$cs = Get-CimInstance Win32_ComputerSystem
$bios = Get-CimInstance Win32_BIOS
W ("MACHINE: " + $cs.Manufacturer + " / " + $cs.Model + " / SKU=" + $cs.SystemSKUNumber + " / BIOS=" + $bios.SMBIOSBIOSVersion)

# --- Transport selection ---
$instance = $null
$transport = ''
try {
    $instance = Get-CimInstance -Namespace 'root\WMI' -ClassName 'MiCommonInterface' -ErrorAction Stop | Select-Object -First 1
    if ($instance) { $transport = 'CimInstance/Invoke-CimMethod' }
} catch { W ("CimInstance enumeration failed: " + $_.Exception.Message) }

$mgmtObj = $null
if (-not $instance) {
    try {
        $mgmtClass = [System.Management.ManagementClass]::new('root\WMI:MiCommonInterface')
        $coll = $mgmtClass.GetInstances()
        $mgmtObj = @($coll)[0]
        if ($mgmtObj) { $transport = 'System.Management/ManagementObject' }
    } catch { W ("System.Management enumeration failed: " + $_.Exception.Message) }
}
if (-not $instance -and -not $mgmtObj) { W "ERROR: MiCommonInterface has no instance"; exit 3 }
W ("TRANSPORT: " + $transport)
if ($instance) { W ("INSTANCE: " + $instance.InstanceName) } else { W ("INSTANCE: " + $mgmtObj['InstanceName']) }

function Invoke-Mifs {
    param([byte]$Op, [byte]$Cmd, [byte]$Arg = 0, [byte]$Arg2 = 0)
    $in = New-Object 'byte[]' 32
    $in[1] = $Op; $in[3] = $Cmd; $in[4] = $Arg; $in[6] = $Arg2
    if ($script:instance) {
        $r = Invoke-CimMethod -InputObject $script:instance -MethodName 'MiInterface' -Arguments @{ InData = $in } -ErrorAction Stop
        $out = @($r.OutData)
        return [pscustomobject]@{ op = $Op; cmd = $Cmd; arg = $Arg; arg2 = $Arg2; out = $out; reserved = $r.Reserved; ret = $r.ReturnValue }
    } else {
        $p = $script:mgmtObj.GetMethodParameters('MiInterface')
        $p['InData'] = $in
        $r = $script:mgmtObj.InvokeMethod('MiInterface', $p, $null)
        $out = @($r['OutData'])
        return [pscustomobject]@{ op = $Op; cmd = $Cmd; arg = $Arg; arg2 = $Arg2; out = $out; reserved = $r['Reserved']; ret = $r['ReturnValue'] }
    }
}
function HexOf($bytes) { (($bytes | ForEach-Object { $_.ToString('X2') }) -join ' ') }
function Call-Get {
    param([byte]$Cmd, [byte]$Arg = 0, [byte]$Arg2 = 0, [string]$Note = '')
    try {
        $r = Invoke-Mifs -Op 0xFA -Cmd $Cmd -Arg $Arg -Arg2 $Arg2
        W ("GET cmd=0x{0:X2} arg=0x{1:X2} arg2=0x{2:X2} -> OUT[{3}] ret={4} {5}" -f $Cmd, $Arg, $Arg2, (HexOf $r.out), $r.ret, $Note)
        return $r
    } catch {
        W ("GET cmd=0x{0:X2} arg=0x{1:X2} FAILED: {2}" -f $Cmd, $Arg, $_.Exception.Message)
        return $null
    }
}

$records = New-Object System.Collections.Generic.List[object]

W "`n=== 1. Dialect detection (GET 0x08) ==="
$r = Call-Get -Cmd 0x08 -Note 'perf mode / dialect'
if ($r) { $records.Add($r) }
$dialect = 'unknown'
if ($r -and $r.out.Count -gt 1) {
    if ($r.out[1] -eq 0x80 -or $r.out[1] -eq 0xE0) { $dialect = 'Classic' }
    elseif ($r.out[1] -eq 0x08) { $dialect = 'Echo' }
}
W ("DIALECT: " + $dialect)

W "`n=== 2. Charge group GET 0x10 (arg 0x00..0x08) ==="
foreach ($a in 0..8) {
    $r = Call-Get -Cmd 0x10 -Arg ([byte]$a)
    if ($r) { $records.Add($r) }
}

W "`n=== 3. Charge threshold GET 0x10/0x02 with arg2 0..9 ==="
foreach ($a2 in 0..9) {
    $r = Call-Get -Cmd 0x10 -Arg 0x02 -Arg2 ([byte]$a2)
    if ($r) { $records.Add($r) }
}

W "`n=== 4. Full GET sweep cmd 0x01..0x30 (arg=0) ==="
foreach ($c in 1..0x30) {
    $r = Call-Get -Cmd ([byte]$c)
    if ($r) { $records.Add($r) }
}

W "`n=== 5. Standard battery WMI telemetry ==="
$telemetry = [ordered]@{}
foreach ($cn in @('BatteryStatus','BatteryFullChargedCapacity','BatteryStaticData','BatteryCycleCount','BatteryTemperature','BatteryRuntime')) {
    try {
        $items = @(Get-CimInstance -Namespace 'root\WMI' -ClassName $cn -ErrorAction Stop)
        $telemetry[$cn] = @($items | ForEach-Object {
            $h = [ordered]@{}
            foreach ($p in $_.CimInstanceProperties) { if ($p.Name -ne 'InstanceName') { $h[$p.Name] = $p.Value } }
            $h
        })
        W ("  " + $cn + ": " + ($telemetry[$cn].Count) + " instance(s)")
        foreach ($it in $telemetry[$cn]) { W ("    " + ($it | ConvertTo-Json -Compress -Depth 4)) }
    } catch { W ("  " + $cn + ": " + $_.Exception.Message) }
}

$result = [ordered]@{
    timestamp = (Get-Date).ToString('o')
    machine = [ordered]@{ manufacturer = $cs.Manufacturer; model = $cs.Model; sku = $cs.SystemSKUNumber; bios = $bios.SMBIOSBIOSVersion }
    transport = $transport
    instance = if ($instance) { $instance.InstanceName } else { $mgmtObj['InstanceName'] }
    dialect = $dialect
    probes = @($records | ForEach-Object {
        [ordered]@{ op = $_.op; cmd = $_.cmd; arg = $_.arg; arg2 = $_.arg2; out = @($_.out); hex = (HexOf $_.out); ret = $_.ret }
    })
    telemetry = $telemetry
}
$result | ConvertTo-Json -Depth 8 | Set-Content -Path $JsonPath -Encoding UTF8
$log | Set-Content -Path $ReportPath -Encoding UTF8
W "`nSAVED: $JsonPath"
W "SAVED: $ReportPath"
