# Builds the ONE-FILE version to give to other people: dist\Underscore Setup.exe (the setup program)
# It carries .NET inside, so it runs on any 64-bit Windows 10/11 without installing anything.
# (The everyday build in app\ is small but needs .NET 10 and its side files.)
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
# the small right-click helper is carried inside the program: built fresh first, so the file to give away never holds an old one
$menu = & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'menu\build.ps1')
if (-not ($menu -contains 'MENU BUILD OK')) { $menu; 'PUBLISH FAIL (the right-click helper did not build)'; exit 1 }
if (Test-Path $dist) { Get-ChildItem -LiteralPath $dist -File | Remove-Item -Force -Confirm:$false }
Push-Location (Join-Path $root 'src')
$out = dotnet publish Underscore.csproj -c Release -r win-x64 --self-contained true --nologo -v q `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -p:AppendRuntimeIdentifierToOutputPath=true -p:OutputPath=../obj-standalone/ -o $dist 2>&1
$code = $LASTEXITCODE
Pop-Location
$out | Select-String -Pattern ': error|warning CS' | Sort-Object -Unique | Select-Object -First 20
$built = Join-Path $dist 'Underscore.exe'
if ($code -ne 0 -or -not (Test-Path $built)) { 'PUBLISH FAIL'; exit 1 }
# the file's NAME decides what it is: with "setup" in it, it is the setup program (it installs itself as Underscore.exe)
$exe = Join-Path $dist 'Underscore Setup.exe'
Move-Item -LiteralPath $built -Destination $exe -Force
Get-ChildItem -LiteralPath $dist | ForEach-Object { '{0,-28} {1,8:n1} MB' -f $_.Name, ($_.Length / 1MB) }
'sha256 ' + (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
'PUBLISH OK'
exit 0
