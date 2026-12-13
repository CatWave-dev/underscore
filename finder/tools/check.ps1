# Builds Finder and runs every test. The last line is CHECK PASS or CHECK FAIL.
# Everything happens in test-tmp (made by the tests, marked, wiped before and after). The tests make their own
# folders and files and never read a real drive.
#   -NoBuild   test the exe that is already in app\
param([switch]$NoBuild)

# the tests run in English; the window test and the pictures run a second time in French (docs\FRENCH.md section 5)
$env:UNDERSCORE_LANG = 'en'

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'app\Finder.exe'
$tmp = Join-Path $root 'test-tmp'
$docs = Join-Path $root 'docs'
$fail = 0

function Step([string]$name, [bool]$ok, [string]$detail = '') {
    if (-not $ok) { $script:fail++ }
    ('{0}  {1}{2}' -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $name, $(if ($detail) { "   [$detail]" } else { '' }))
}

function Run([string[]]$arguments) {
    $p = Start-Process -FilePath $exe -ArgumentList $arguments -Wait -PassThru
    $p.ExitCode
}

function Result([string]$name, [string]$file, [int]$code, [string]$marker) {
    $text = if (Test-Path $file) { Get-Content $file -Encoding UTF8 } else { @() }
    $text | Where-Object { $_ -match '^(FAIL|SKIP)' }
    Step $name ($code -eq 0 -and ($text -join "`n") -match $marker) ($text | Select-Object -Last 1)
}

# the test folder is wiped only when a test made it (it holds the mark file)
function Wipe() {
    if ((Test-Path $tmp) -and ($tmp -match 'finder') -and (Test-Path (Join-Path $tmp '.underscore-test'))) {
        cmd /c rmdir /s /q "\\?\$tmp" 2>$null
    }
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

# every text has its French, no table line unused, no clash (reads the sources, runs nothing)
$words = @(& (Join-Path (Split-Path -Parent $root) 'tools\words.ps1') -Tool finder)
$words | Where-Object { $_ -notmatch '^WORDS ' } | Select-Object -First 20 | ForEach-Object { '      ' + $_ }
$last = $words | Select-Object -Last 1
Step 'words (French table)' ($last -match '^WORDS PASS') $last

Wipe
# an EMPTY folder left by an earlier run is nobody's: it is simply used again
if ((Test-Path $tmp) -and @(Get-ChildItem -LiteralPath $tmp -Force).Count -gt 0) { Step 'test folder' $false "$tmp exists and was not made by a test: not touched"; "CHECK FAIL ($fail)"; exit 1 }
New-Item -ItemType Directory -Force -Path $tmp, $docs | Out-Null
Set-Content -LiteralPath (Join-Path $tmp '.underscore-test') -Value 'made by finder\tools\check.ps1: may be wiped'

# 1. reading and searching: real folders and files made by the test, and a million made-up names
$res = Join-Path $tmp 'selftest.txt'
$code = Run @('--selftest', "`"$tmp\finder-self`"", "`"$res`"")
Result 'self-test (reading, searching, filters, speed, memory)' $res $code 'SELFTEST PASS'
if (Test-Path $res) { Get-Content $res -Encoding UTF8 | Where-Object { $_ -match 'memory|under 100 ms|a million things|speed:|fingerprint saves' } | ForEach-Object { '      ' + $_ } }

# 2. the window, driven through its own handlers (off screen), with real folders and files
$res = Join-Path $tmp 'uitest.txt'
$code = Run @('--uitest', "`"$tmp\finder-ui`"", "`"$res`"")
Result 'window test' $res $code 'UITEST PASS'

# 2b. the same window test in French: the same steps, the expected words through Lang
$env:UNDERSCORE_LANG = 'fr'
$res = Join-Path $tmp 'uitest-fr.txt'
$code = Run @('--uitest', "`"$tmp\finder-ui-fr`"", "`"$res`"")
$env:UNDERSCORE_LANG = 'en'
Result 'window test in French' $res $code 'UITEST PASS'

# 3. the wrong arguments: a usage line and exit code 2, no window
$res = Join-Path $tmp 'usage.txt'
$code = Run @('--selftest', "`"$res`"")
Step 'wrong arguments: usage line, exit code 2' ($code -eq 2 -and (Test-Path $res) -and ((Get-Content $res -Raw) -match 'usage')) "$code"
# ...but a .txt file that already exists (someone's own) is never written over
$mine = Join-Path $tmp 'his own notes.txt'
Set-Content -LiteralPath $mine -Value 'his own text' -Encoding UTF8
$code = Run @('--uitest', "`"$mine`"")
Step 'wrong arguments: an existing .txt file is left as it was' ($code -eq 2 -and ((Get-Content -LiteralPath $mine -Raw).Trim() -eq 'his own text')) "$code"

# F8 (round 3): a test output never replaces a file that is there: refused with exit code 2, the file left as it was
$taken = Join-Path $tmp 'taken.png'
Set-Content -LiteralPath $taken -Value 'his own picture' -Encoding UTF8
$c1 = Run @('--shot', "`"$taken`"", 'empty')
$c2 = Run @('--selftest', "`"$tmp\finder-self2`"", "`"$taken`"")
$c3 = Run @('--uitest', "`"$tmp\finder-ui2`"", "`"$taken`"")
Step 'F8: a picture or result file that is there already is never written over (exit code 2)' ($c1 -eq 2 -and $c2 -eq 2 -and $c3 -eq 2 -and ((Get-Content -LiteralPath $taken -Raw).Trim() -eq 'his own picture') -and -not (Test-Path "$tmp\finder-ui2")) "$c1 $c2 $c3"

# 4. pictures of the window, drawn off screen with made-up rows (look at them: docs\shot-*.png)
foreach ($lang in 'en', 'fr') {
    $env:UNDERSCORE_LANG = $lang
    $tail = if ($lang -eq 'fr') { '-fr' } else { '' }
    foreach ($state in 'empty', 'results', 'reading', 'menu', 'update', 'duplicates', 'delete') {
        $png = Join-Path $docs "shot-$state$tail.png"
        Remove-Item $png -ErrorAction SilentlyContinue
        $code = Run @('--shot', "`"$png`"", $state)
        Step "picture: $state$(if ($lang -eq 'fr') { ' (French)' })" ($code -eq 0 -and (Test-Path $png) -and (Get-Item $png).Length -gt 15000)
    }
}
$env:UNDERSCORE_LANG = 'en'

Start-Sleep -Milliseconds 300
$left = @(Get-Process Finder -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root*" }).Count
Step 'nothing left running' ($left -eq 0) "$left"
Wipe

if ($fail -eq 0) { 'CHECK PASS' } else { "CHECK FAIL ($fail)"; exit 1 }
