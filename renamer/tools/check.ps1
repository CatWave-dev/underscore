# Builds Renamer and runs every test. The last line is CHECK PASS or CHECK FAIL.
# Everything happens in test-tmp (wiped before and after). The tests make their own folders and files.
#   -NoBuild   test the exe that is already in app\
param([switch]$NoBuild)

$env:UNDERSCORE_LANG = 'en'        # the tests run in English; the window test and the pictures run a second time in French
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'app\Renamer.exe'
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

# 0. the words: every text has its French, no table line unused, no clash (reads the sources, runs nothing)
$words = & (Join-Path (Split-Path -Parent $root) 'tools\words.ps1') -Tool renamer 2>&1
$words | Where-Object { $_ -notmatch '^WORDS (PASS|FAIL)' } | Select-Object -First 20
Step 'words (tools\words.ps1)' ((($words | Select-Object -Last 1) -as [string]) -match '^WORDS PASS') (($words | Select-Object -Last 1) -as [string])

# test-tmp is ours. Removed through \\?\ so that a name ending in a space or a dot (tests make such names) goes too:
# Remove-Item cannot remove those.
function Wipe([string]$dir) {
    if (-not ((Test-Path -LiteralPath $dir) -and ($dir -match 'renamer'))) { return }
    try { [IO.Directory]::Delete('\\?\' + $dir, $true) } catch { Remove-Item -LiteralPath $dir -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue }
}
Wipe $tmp
if (Test-Path -LiteralPath $tmp) { Step 'test-tmp could be cleared' $false; 'CHECK FAIL'; exit 1 }
New-Item -ItemType Directory -Force -Path $tmp, $docs | Out-Null

# 1. the engine: real files and folders renamed, put back, rings, clashes, odd names
$res = Join-Path $tmp 'selftest.txt'
$code = Run @('--selftest', "`"$tmp\renamer-engine`"", "`"$res`"")
Result 'engine self-test (real files renamed)' $res $code 'SELFTEST PASS'

# 2. the window, driven through its own handlers (off screen), with real files
$res = Join-Path $tmp 'uitest.txt'
$code = Run @('--uitest', "`"$tmp\renamer-ui`"", "`"$res`"")
Result 'window test (English)' $res $code 'UITEST PASS'

# 2b. the same window test in French: the same steps, the texts it expects go through Lang
$env:UNDERSCORE_LANG = 'fr'
$res = Join-Path $tmp 'uitest-fr.txt'
$code = Run @('--uitest', "`"$tmp\renamer-ui-fr`"", "`"$res`"")
$env:UNDERSCORE_LANG = 'en'
Result 'window test (French)' $res $code 'UITEST PASS'

# 3. pictures of the window, drawn off screen with made-up lines (look at them: docs\shot-*.png, docs\shot-*-fr.png)
foreach ($lang in 'en', 'fr') {
    $env:UNDERSCORE_LANG = $lang
    $tail = if ($lang -eq 'fr') { '-fr' } else { '' }
    foreach ($state in 'empty', 'ready', 'more', 'done') {
        $png = Join-Path $docs "shot-$state$tail.png"
        Remove-Item $png -ErrorAction SilentlyContinue
        $code = Run @('--shot', "`"$png`"", $state)
        Step "picture: $state$tail" ($code -eq 0 -and (Test-Path $png) -and (Get-Item $png).Length -gt 15000)
    }
}
$env:UNDERSCORE_LANG = 'en'

# 4. a test mode with the wrong arguments says how it is used and opens no window
$p = Start-Process -FilePath $exe -ArgumentList @('--selftest') -Wait -PassThru
Step 'wrong arguments: a usage line, exit code 2' ($p.ExitCode -eq 2) "$($p.ExitCode)"
# ... and a .txt named last is written only when it does not exist yet: a file of his is never overwritten
$his = Join-Path $tmp 'his notes.txt'
[IO.File]::WriteAllText($his, 'his own words')
$p = Start-Process -FilePath $exe -ArgumentList @('--selftest', "`"$his`"") -Wait -PassThru
$kept = [IO.File]::ReadAllText($his) -eq 'his own words'
$new = Join-Path $tmp 'usage.txt'
$p2 = Start-Process -FilePath $exe -ArgumentList @('--selftest', "`"$new`"") -Wait -PassThru
$said = (Test-Path $new) -and ([IO.File]::ReadAllText($new) -match 'usage')
Step 'wrong arguments naming a file that exists: it is not overwritten; a new .txt gets the usage' ($p.ExitCode -eq 2 -and $kept -and $p2.ExitCode -eq 2 -and $said) "$($p.ExitCode) $kept $($p2.ExitCode) $said"
# F8: a test never writes over a file that is already there (its result file, or a picture): exit 2, the file untouched
$old = Join-Path $tmp 'old result.txt'
[IO.File]::WriteAllText($old, 'an earlier result')
$p = Start-Process -FilePath $exe -ArgumentList @('--selftest', "`"$tmp\renamer-again`"", "`"$old`"") -Wait -PassThru
$oldPng = Join-Path $tmp 'old picture.png'
[IO.File]::WriteAllText($oldPng, 'an earlier picture')
$p2 = Start-Process -FilePath $exe -ArgumentList @('--shot', "`"$oldPng`"", 'ready') -Wait -PassThru
$untouched = ([IO.File]::ReadAllText($old) -eq 'an earlier result') -and ([IO.File]::ReadAllText($oldPng) -eq 'an earlier picture') -and -not (Test-Path "$tmp\renamer-again")
Step 'a test output that is already there is never written over (exit 2, file untouched)' ($p.ExitCode -eq 2 -and $p2.ExitCode -eq 2 -and $untouched) "$($p.ExitCode) $($p2.ExitCode) $untouched"
$left = @(Get-Process Renamer -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root*" }).Count
Step 'nothing left running' ($left -eq 0) "$left"
Wipe $tmp
Step 'test-tmp cleared afterwards' (-not (Test-Path -LiteralPath $tmp))

if ($fail -eq 0) { 'CHECK PASS' } else { "CHECK FAIL ($fail)"; exit 1 }
