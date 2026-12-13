# Builds the ONE-FILE version to give to other people: dist\Squeezer.exe
# It carries .NET inside, so it runs on any 64-bit Windows 10/11 without installing anything.
# (The everyday build in app\ is small but needs .NET 10 and its side files.)
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
if (Test-Path $dist) { Get-ChildItem -LiteralPath $dist -File | Remove-Item -Force -Confirm:$false }
Push-Location (Join-Path $root 'src')
$out = dotnet publish Squeezer.csproj -c Release -r win-x64 --self-contained true --nologo -v q `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -p:AppendRuntimeIdentifierToOutputPath=true -p:OutputPath=../obj-standalone/ -o $dist 2>&1
$code = $LASTEXITCODE
Pop-Location
$out | Select-String -Pattern ': error|warning CS' | Sort-Object -Unique | Select-Object -First 20
$exe = Join-Path $dist 'Squeezer.exe'
if ($code -ne 0 -or -not (Test-Path $exe)) { 'PUBLISH FAIL'; exit 1 }
Get-ChildItem -LiteralPath $dist | ForEach-Object { '{0,-28} {1,8:n1} MB' -f $_.Name, ($_.Length / 1MB) }
'sha256 ' + (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
'PUBLISH OK'
exit 0
