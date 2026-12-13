# Builds ondesk.exe from OnDesk.cs with the C# compiler that is part of Windows (nothing to install).
#   -Out <file>   build somewhere else (for example ondesk-next.exe while the old one is in use)
param([string]$Out = (Join-Path $PSScriptRoot 'ondesk.exe'))
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { 'the C# compiler of Windows was not found'; exit 1 }
& $csc /nologo /target:exe /optimize+ /platform:anycpu "/out:$Out" (Join-Path $PSScriptRoot 'OnDesk.cs')
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $Out)) { 'ONDESK BUILD FAIL'; exit 1 }
'{0}  {1:N0} bytes' -f $Out, (Get-Item $Out).Length
'ONDESK BUILD OK'
