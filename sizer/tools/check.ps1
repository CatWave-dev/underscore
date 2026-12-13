# Builds Sizer and runs every test. The last line is CHECK PASS or CHECK FAIL.
#   -NoBuild   test the exe that is already in app\
param([switch]$NoBuild)

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'app\Sizer.exe'
$tmp = Join-Path $root 'test-tmp'
$docs = Join-Path $root 'docs'
$fail = 0
$env:UNDERSCORE_LANG = 'en'          # every test below runs in English, unless it says otherwise (docs\FRENCH.md)

function Step([string]$name, [bool]$ok, [string]$detail = '') {
    if (-not $ok) { $script:fail++ }
    ('{0}  {1}{2}' -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $name, $(if ($detail) { "   [$detail]" } else { '' }))
}

function Run([string[]]$arguments) {
    $p = Start-Process -FilePath $exe -ArgumentList $arguments -Wait -PassThru
    $p.ExitCode
}

if (-not $NoBuild) {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    Push-Location (Join-Path $root 'src')
    $out = dotnet build -c Release --nologo -v q 2>&1
    $code = $LASTEXITCODE
    Pop-Location
    $out | Select-String -Pattern ': error|warning CS' | Sort-Object -Unique | Select-Object -First 30
    Step 'build' ($code -eq 0)
    if ($code -ne 0) { 'CHECK FAIL'; exit 1 }
}

# F8: the previous run's outputs go first; clean-ups never go through links (rd removes a junction, never what it points to)
function Clear-Own([string]$dir) { if ((Test-Path -LiteralPath $dir) -and ($dir -match 'sizer')) { cmd /c rd /s /q "`"$dir`"" | Out-Null } }
Clear-Own $tmp
New-Item -ItemType Directory -Force -Path $tmp, $docs | Out-Null

# 0. the words: every text has its French, no table line unused, no clash (reads the sources, runs nothing)
$words = & (Join-Path (Split-Path -Parent $root) 'tools\words.ps1') -Tool sizer
$words | Where-Object { $_ -notmatch '^WORDS PASS' }
Step 'words' ($LASTEXITCODE -eq 0 -and ($words | Select-Object -Last 1) -match '^WORDS PASS') ($words | Select-Object -Last 1)

# 1. the scanner
$res = Join-Path $tmp 'selftest.txt'
Remove-Item $res -ErrorAction SilentlyContinue
$code = Run @('--selftest', "`"$tmp\engine`"", "`"$res`"")
$text = if (Test-Path $res) { Get-Content $res } else { @() }
$text | Where-Object { $_ -match '^FAIL' }
Step 'scanner self-test' ($code -eq 0 -and ($text -join "`n") -match 'SELFTEST PASS') ($text | Select-Object -Last 1)

# 2. the window, driven through its own handlers (off screen)
$res = Join-Path $tmp 'uitest.txt'
Remove-Item $res -ErrorAction SilentlyContinue
Clear-Own "$tmp\ui"
$code = Run @('--uitest', "`"$tmp\ui`"", "`"$res`"")
$text = if (Test-Path $res) { Get-Content $res } else { @() }
$text | Where-Object { $_ -match '^FAIL' }
Step 'window test' ($code -eq 0 -and ($text -join "`n") -match 'UITEST PASS') ($text | Select-Object -Last 1)

# 2b. the same window test in French: the same steps, the words it expects come through Lang
$res = Join-Path $tmp 'uitest-fr.txt'
Remove-Item $res -ErrorAction SilentlyContinue
Clear-Own "$tmp\ui-fr"
$env:UNDERSCORE_LANG = 'fr'
$code = Run @('--uitest', "`"$tmp\ui-fr`"", "`"$res`"")
$env:UNDERSCORE_LANG = 'en'
$text = if (Test-Path $res) { Get-Content $res -Encoding utf8 } else { @() }
$text | Where-Object { $_ -match '^FAIL' }
Step 'window test, French' ($code -eq 0 -and ($text -join "`n") -match 'UITEST PASS') ($text | Select-Object -Last 1)

# 3. pictures of the window, drawn off screen with a made-up drive (look at them: docs\shot-*.png)
foreach ($lang in 'en', 'fr') {
    $env:UNDERSCORE_LANG = $lang
    foreach ($state in 'empty', 'scan', 'delete') {
        $png = Join-Path $docs $(if ($lang -eq 'fr') { "shot-$state-fr.png" } else { "shot-$state.png" })
        Remove-Item $png -ErrorAction SilentlyContinue
        $code = Run @('--shot', "`"$png`"", $state)
        Step "picture: $state ($lang)" ($code -eq 0 -and (Test-Path $png) -and (Get-Item $png).Length -gt 15000)
    }
}
$env:UNDERSCORE_LANG = 'en'

# 4. a test switch with wrong arguments: exit code 2, no window, nothing written (run from inside the test folder)
$wrong = Join-Path $tmp 'wrong'
New-Item -ItemType Directory -Force -Path $wrong | Out-Null
$cases = @(
    @('--selftest'),
    @('--selftest', "`"$wrong\only-a-folder`""),
    @('--uitest', "`"$wrong\ui`""),
    @('--scan', "`"$wrong`""),
    @('--shot'),
    @('--shot', "`"$wrong\x.png`"", 'nonsense')
)
foreach ($c in $cases) {
    $p = Start-Process -FilePath $exe -ArgumentList $c -WorkingDirectory $wrong -Wait -PassThru
    $written = @(Get-ChildItem -LiteralPath $wrong -Force).Count
    Step ("wrong arguments: " + ($c -join ' ').Replace($wrong, '<tmp>')) ($p.ExitCode -eq 2 -and $written -eq 0) ("exit " + $p.ExitCode + ", files " + $written)
}

# 5. F8: a test output never replaces a file
$keep = Join-Path $wrong 'exists.txt'
Set-Content -LiteralPath $keep -Value 'his file' -Encoding ascii
$p = Start-Process -FilePath $exe -ArgumentList @('--selftest', "`"$wrong\st`"", "`"$keep`"") -WorkingDirectory $wrong -Wait -PassThru
$p2 = Start-Process -FilePath $exe -ArgumentList @('--shot', "`"$keep`"", 'empty') -WorkingDirectory $wrong -Wait -PassThru
Step 'a test never writes over an existing file' ($p.ExitCode -eq 2 -and $p2.ExitCode -eq 2 -and (Get-Content -LiteralPath $keep) -eq 'his file' -and -not (Test-Path "$wrong\st")) ("exit " + $p.ExitCode + "/" + $p2.ExitCode)

Clear-Own $tmp

if ($fail -eq 0) { 'CHECK PASS' } else { "CHECK FAIL ($fail)"; exit 1 }
