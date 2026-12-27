$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$bin = Join-Path $root 'bin'
$exe = Join-Path $bin 'BatteryCare.exe'
if (-not (Test-Path $exe)) { throw "BatteryCare.exe not found. Run build.ps1 first." }
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$drawing = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Drawing.dll'
$presentationCore = 'C:\Windows\Microsoft.NET\assembly\GAC_64\PresentationCore\v4.0_4.0.0.0__31bf3856ad364e35\PresentationCore.dll'
$windowsBase = 'C:\Windows\Microsoft.NET\assembly\GAC_MSIL\WindowsBase\v4.0_4.0.0.0__31bf3856ad364e35\WindowsBase.dll'

# Test binaries live in an ASCII directory; BatteryCare.exe is referenced from its normal output directory.
$tmp = 'C:\BatteryCareBuild\tests-bin'
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
Copy-Item -Path $exe -Destination (Join-Path $tmp 'BatteryCare.exe') -Force
foreach ($name in @('HardwareRoutingTests', 'CoreBehaviorTests')) {
    $source = Join-Path $root "tests\$name.cs"
    $out = Join-Path $tmp "$name.exe"
    & $csc /nologo /target:exe /platform:x64 "/out:$out" "/r:$exe" "/r:$drawing" "/r:$presentationCore" "/r:$windowsBase" $source
    if ($LASTEXITCODE -ne 0) { throw "Compile failed: $name" }
    & $out
    if ($LASTEXITCODE -ne 0) { throw "Tests failed: $name (exit $LASTEXITCODE)" }
}
Write-Host 'All test executables passed.'
