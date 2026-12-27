# BatteryCare - stage 2 probe: ACPI table dump + tolerant MIFS GET sweep
$ErrorActionPreference = 'Stop'
$OutDir = Join-Path $env:TEMP 'batterycare-probe'
$AcpiDir = Join-Path $OutDir 'acpi'
New-Item -ItemType Directory -Force -Path $AcpiDir | Out-Null
$Report = Join-Path $OutDir 'probe2-report.txt'
$Json = Join-Path $OutDir 'probe2-result.json'
Set-Content -Path $Report -Value ("PROBE2 START " + (Get-Date).ToString('o')) -Encoding UTF8
function W([string]$s) { Add-Content -Path $Report -Value $s -Encoding UTF8 }

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
$adm = (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
W ("ADMIN=" + $adm)
if (-not $adm) { exit 2 }

# 1. Dump ACPI tables from HKLM\HARDWARE\ACPI
$dumped = New-Object System.Collections.Generic.List[object]
foreach ($key in @(Get-ChildItem 'HKLM:\HARDWARE\ACPI' -ErrorAction SilentlyContinue)) {
    if ($key.PSChildName -notmatch '^(DSDT|SSDT|SSD\d|FADT|RSDT)') { continue }
    foreach ($sub in @($key) + @(Get-ChildItem $key.PSPath -ErrorAction SilentlyContinue)) {
        foreach ($vn in $sub.GetValueNames()) {
            $bytes = $sub.GetValue($vn)
            if ($bytes -is [byte[]] -and $bytes.Length -gt 8) {
                $name = ($sub.PSChildName + '_' + $vn + '_' + $key.PSChildName).Replace('\','_')
                $path = Join-Path $AcpiDir ($name + '.aml')
                [System.IO.File]::WriteAllBytes($path, $bytes)
                $txt = [System.Text.Encoding]::ASCII.GetString($bytes)
                $hits = @()
                foreach ($pat in @('MIFS','WMAA','LN L','LONL','AFBC','WMI','_DSM','EC_','BAT0','ADPW','SOH1')) {
                    if ($txt.Contains($pat)) { $hits += $pat }
                }
                $sig = [System.Text.Encoding]::ASCII.GetString($bytes,0,[Math]::Min(4,$bytes.Length))
                $dumped.Add([pscustomobject]@{file=$path; size=$bytes.Length; sig=$sig; hits=($hits -join ',')})
                W ("ACPI " + $name + " size=" + $bytes.Length + " sig=" + $sig + " hits=" + ($hits -join ','))
            }
        }
    }
}
W ("ACPI TABLES DUMPED: " + $dumped.Count)

# 2. Tolerant MIFS GET sweep
$instance = Get-CimInstance -Namespace 'root\WMI' -ClassName 'MiCommonInterface' -ErrorAction Stop | Select-Object -First 1
W ("INSTANCE: " + $instance.InstanceName)
function Call-Get([byte]$cmd, [byte]$arg, [byte]$arg2) {
    $in = New-Object 'byte[]' 32
    $in[1] = 0xFA; $in[3] = $cmd; $in[4] = $arg; $in[6] = $arg2
    try {
        $r = Invoke-CimMethod -InputObject $instance -MethodName 'MiInterface' -Arguments @{ InData = $in } -ErrorAction Stop
        $out = @($r.OutData)
        return [pscustomobject]@{cmd=$cmd; arg=$arg; arg2=$arg2; ok=$true; ret=$r.ReturnValue; out=@($out); hex=(($out | ForEach-Object { $_.ToString('X2') }) -join ' ')}
    } catch {
        return [pscustomobject]@{cmd=$cmd; arg=$arg; arg2=$arg2; ok=$false; err=$_.Exception.Message; out=@(); hex=''}
    }
}

$all = New-Object System.Collections.Generic.List[object]
W "`n=== GET sweep cmd 0x01..0x60 arg=0 ==="
foreach ($c in 1..0x60) {
    $r = Call-Get ([byte]$c) 0 0
    $all.Add($r)
    if ($r.ok) { W ("OK  cmd=0x{0:X2} -> {1}" -f $c, $r.hex) }
}
W "`n=== GET sweep cmd 0x10 arg=0..0x10 arg2=0 ==="
foreach ($a in 0..0x10) {
    $r = Call-Get 0x10 ([byte]$a) 0
    $all.Add($r)
    if ($r.ok) { W ("OK  0x10 arg=0x{0:X2} -> {1}" -f $a, $r.hex) } else { W ("ERR 0x10 arg=0x{0:X2} -> {1}" -f $a, $r.err) }
}
W "`n=== GET sweep cmd 0x08/0x09/0x0A/0x0B arg=0..0x08 ==="
foreach ($c in @(0x08,0x09,0x0A,0x0B)) {
    foreach ($a in 0..8) {
        $r = Call-Get ([byte]$c) ([byte]$a) 0
        $all.Add($r)
        if ($r.ok) { W ("OK  cmd=0x{0:X2} arg=0x{1:X2} -> {2}" -f $c, $a, $r.hex) }
    }
}

W "`n=== WMI event classes ==="
Get-CimClass -Namespace 'root\WMI' -ErrorAction SilentlyContinue | Where-Object { $_.CimClassName -match 'HID_EVENT|WMAA|MIFS|Charge' } | ForEach-Object { W ("  " + $_.CimClassName) }

$res = [ordered]@{
    timestamp = (Get-Date).ToString('o')
    acpi = @($dumped)
    probes = @($all | ForEach-Object { [ordered]@{ cmd=$_.cmd; arg=$_.arg; arg2=$_.arg2; ok=$_.ok; ret=$_.ret; err=$_.err; hex=$_.hex } })
}
$res | ConvertTo-Json -Depth 8 | Set-Content -Path $Json -Encoding UTF8
W ("`nSAVED: " + $Json)
