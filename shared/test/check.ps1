# Builds the small program that tests F:\underscore\shared\Lang.cs and runs it. Last line: LANGTEST PASS (n) or LANGTEST FAIL.
# It opens a small window: run it through tools\quiet\ondesk.exe while the owner is at the PC.
$here = $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:UNDERSCORE_LANG = $null
$out = Join-Path $here 'bin\result.txt'
$b = & dotnet build (Join-Path $here 'LangTest.csproj') -c Release --nologo -v q 2>&1
$b | Select-String -Pattern ': error|warning CS' | Sort-Object -Unique | Select-Object -First 20
if ($LASTEXITCODE -ne 0) { 'LANGTEST FAIL (did not build)'; exit 1 }
Remove-Item -LiteralPath $out -ErrorAction SilentlyContinue
$p = Start-Process -FilePath (Join-Path $here 'bin\LangTest.exe') -ArgumentList "`"$out`"" -Wait -PassThru
$text = if (Test-Path -LiteralPath $out) { Get-Content -LiteralPath $out -Encoding UTF8 } else { @('LANGTEST FAIL (no result)') }
$text | Where-Object { $_ -match '^FAIL' }
$text | Select-Object -Last 1
exit $p.ExitCode
