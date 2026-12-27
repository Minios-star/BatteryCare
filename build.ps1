$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root 'src'
$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force -Path $bin | Out-Null

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$fw  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$gac = 'C:\Windows\Microsoft.NET\assembly'
$wpf = @(
  "$gac\GAC_MSIL\PresentationFramework\v4.0_4.0.0.0__31bf3856ad364e35\PresentationFramework.dll",
  "$gac\GAC_64\PresentationCore\v4.0_4.0.0.0__31bf3856ad364e35\PresentationCore.dll",
  "$gac\GAC_MSIL\WindowsBase\v4.0_4.0.0.0__31bf3856ad364e35\WindowsBase.dll"
)
$others = @('System.Xaml.dll','System.Management.dll','System.Web.Extensions.dll','System.Windows.Forms.dll',
  'System.Drawing.dll','System.Core.dll','System.Xml.dll','Microsoft.CSharp.dll') | ForEach-Object { Join-Path $fw $_ }
$refs = ($wpf + $others) | ForEach-Object { "/r:$_" }

# csc.exe (4.0) 在含中文的路径上解析 /out: 与 /win32manifest: 会失败，使用 ASCII 临时目录编译后复制回项目
$tmp = 'C:\BatteryCareBuild'
# 每次从空的暂存目录复制，避免已删除/重命名的源文件残留后被一并编译进发布产物。
if (Test-Path "$tmp\src") { Remove-Item -Path "$tmp\src" -Recurse -Force }
New-Item -ItemType Directory -Force -Path "$tmp\src\UI","$tmp\bin" | Out-Null
Copy-Item -Path "$src\*" -Destination "$tmp\src" -Recurse -Force
Copy-Item -Path "$root\app.manifest" -Destination "$tmp\app.manifest" -Force
$appIcon = Join-Path $root 'assets\BatteryCare.ico'
if (-not (Test-Path -LiteralPath $appIcon)) { throw "Application icon missing: $appIcon" }
Copy-Item -LiteralPath $appIcon -Destination "$tmp\BatteryCare.ico" -Force
$files = Get-ChildItem -Path "$tmp\src" -Filter '*.cs' -Recurse | ForEach-Object { $_.FullName }
$m = "/win32manifest:$tmp\app.manifest"
$o = "/out:$tmp\bin\BatteryCare.exe"
$buildArgs = @('/nologo','/target:winexe','/optimize+','/platform:x64',$m,"/win32icon:$tmp\BatteryCare.ico",$o) + $refs + $files
& $csc @buildArgs
if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }
Copy-Item -Path "$tmp\bin\BatteryCare.exe" -Destination (Join-Path $bin 'BatteryCare.exe') -Force
Write-Host "Built: $(Join-Path $bin 'BatteryCare.exe')"
