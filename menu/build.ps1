# Builds bin\UnderscoreMenu.exe from Stub.cs with the C# compiler that is part of Windows (nothing to install).
# The hub carries that small exe inside itself and writes it next to Underscore.exe when it is installed.
$here = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { 'the C# compiler of Windows was not found'; exit 1 }
$bin = Join-Path $here 'bin'
New-Item -ItemType Directory -Force -Path $bin | Out-Null
$out = Join-Path $bin 'UnderscoreMenu.exe'
$ico = Join-Path (Split-Path -Parent $here) 'src\underscore.ico'
$icon = if (Test-Path $ico) { "/win32icon:$ico" } else { $null }
& $csc /nologo /target:winexe /optimize+ /platform:anycpu "/out:$out" $icon (Join-Path $here 'Stub.cs')
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $out)) { 'MENU BUILD FAIL'; exit 1 }
'{0}  {1:N0} bytes' -f $out, (Get-Item $out).Length
'MENU BUILD OK'
