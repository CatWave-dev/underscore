# Builds Cutter and runs every test. The last line is CHECK PASS or CHECK FAIL.
# Everything happens in test-tmp (wiped before and after). The tests make their own folders and files.
#   -NoBuild   test the exe that is already in app\
#   -OutDir    build into (and test) another folder, when app\Cutter.exe is held by a Cutter that is still open
param([switch]$NoBuild, [string]$OutDir = '')

$root = Split-Path -Parent $PSScriptRoot
$env:UNDERSCORE_LANG = 'en'           # every test runs in English unless a step says otherwise (docs\FRENCH.md in the hub)
$exe = if ($OutDir) { Join-Path $OutDir 'Cutter.exe' } else { Join-Path $root 'app\Cutter.exe' }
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
    $out = if ($OutDir) { dotnet build -c Release --nologo -v q "-p:OutDir=$($OutDir.TrimEnd('\'))\" 2>&1 } else { dotnet build -c Release --nologo -v q 2>&1 }
    $code = $LASTEXITCODE
    Pop-Location
    $out | Select-String -Pattern ': error|warning CS' | Sort-Object -Unique | Select-Object -First 30
    Step 'build' ($code -eq 0)
    if ($code -ne 0) { 'CHECK FAIL'; exit 1 }
}

# 0. the words: every text has French, no unused line, no clash (reads the sources, runs nothing)
$wordsOut = & (Join-Path (Split-Path -Parent $root) 'tools\words.ps1') -Tool cutter
$wordsOut | Where-Object { $_ -notmatch '^WORDS' } | Select-Object -First 20
Step 'words (tools\words.ps1)' ($LASTEXITCODE -eq 0 -and ($wordsOut | Select-Object -Last 1) -match '^WORDS PASS') ($wordsOut | Select-Object -Last 1)

if ((Test-Path $tmp) -and ($tmp -match 'cutter')) { Remove-Item -LiteralPath $tmp -Recurse -Force -Confirm:$false }
New-Item -ItemType Directory -Force -Path $tmp, $docs | Out-Null

# 1. the engine: real films rendered and read back, pictures edited
$res = Join-Path $tmp 'selftest.txt'
$code = Run @('--selftest', "`"$tmp\cutter-engine`"", "`"$res`"")
Result 'engine self-test (real renders)' $res $code 'SELFTEST PASS'

# 2. the window, driven through its own handlers (off screen), with real files and real saves
$res = Join-Path $tmp 'uitest.txt'
$code = Run @('--uitest', "`"$tmp\cutter-ui`"", "`"$res`"")
Result 'window test' $res $code 'UITEST PASS'

# 2a. the same window test in French: the same steps, the texts it expects come from the French table
$env:UNDERSCORE_LANG = 'fr'
$res = Join-Path $tmp 'uitest-fr.txt'
$code = Run @('--uitest', "`"$tmp\cutter-ui-fr`"", "`"$res`"")
$env:UNDERSCORE_LANG = 'en'
Result 'window test in French' $res $code 'UITEST PASS'

# 2b. the real player (off screen, no sound): films really play, exact pictures arrive, preview copies get made
$res = Join-Path $tmp 'playtest.txt'
$code = Run @('--playtest', "`"$tmp\cutter-play`"", "`"$res`"")
Result 'play test (the real player)' $res $code 'PLAYTEST PASS'

# 2c. his first real save, again: a 3440x1440 60 fps film reframed to a square and SAVED over itself (playing / paused),
#     saved as a new name and saved again; the old file held; the swap failing; the result not readable at once
$res = Join-Path $tmp 'savetest.txt'
$code = Run @('--savetest', "`"$tmp\cutter-save`"", "`"$res`"")
Result 'save test (real saves, the real player)' $res $code 'SAVETEST PASS'

# 3. pictures of the window, drawn off screen with films made on the spot by the engine (look at them: docs\shot-*.png)
#    every picture twice: in English (shot-*.png) and in French (shot-*-fr.png)
foreach ($lang in 'en', 'fr') {
    $env:UNDERSCORE_LANG = $lang
    $end = if ($lang -eq 'en') { '' } else { "-$lang" }
    foreach ($state in 'empty', 'video', 'top', 'picture', 'sound', 'more', 'menu', 'add', 'keys') {
        $png = Join-Path $docs "shot-$state$end.png"
        Remove-Item $png -ErrorAction SilentlyContinue
        $code = Run @('--shot', "`"$png`"", $state)
        Step "picture: $state$end" ($code -eq 0 -and (Test-Path $png) -and (Get-Item $png).Length -gt 6000)
    }
}
$env:UNDERSCORE_LANG = 'en'

# 4. a test switch with wrong arguments: exit code 2 at once, never a window, and an existing .txt is never written over
$mine = Join-Path $tmp 'his notes.txt'
Set-Content -LiteralPath $mine -Value 'his own words' -Encoding UTF8
$fresh = Join-Path $tmp 'usage.txt'
$wrongOk = $true
foreach ($set in @(@('--uitest', "`"$mine`""), @('--selftest', "`"$fresh`""), @('--playtest', 'a', 'b', "`"$mine`""), @('--shot'))) {
    $p = Start-Process -FilePath $exe -ArgumentList $set -PassThru
    if (-not $p.WaitForExit(20000)) { Stop-Process -Id $p.Id -Force; $wrongOk = $false; continue }
    if ($p.ExitCode -ne 2) { $wrongOk = $false }
}
# F8: right arguments, but an output that is already there: refused (exit 2), the file untouched
foreach ($set in @(@('--selftest', "`"$tmp\never-made`"", "`"$mine`""), @('--shot', "`"$mine`"", 'video'))) {
    $p = Start-Process -FilePath $exe -ArgumentList $set -PassThru
    if (-not $p.WaitForExit(20000)) { Stop-Process -Id $p.Id -Force; $wrongOk = $false; continue }
    if ($p.ExitCode -ne 2) { $wrongOk = $false }
}
$kept = (Get-Content -LiteralPath $mine -Raw -Encoding UTF8).Trim() -eq 'his own words'
$said = (Test-Path $fresh) -and ((Get-Content -LiteralPath $fresh -Raw) -match 'usage: Cutter.exe --selftest')
Step 'wrong arguments, or an output that is already there: exit code 2, no window, an existing file untouched, a new one gets the usage' ($wrongOk -and $kept -and $said) "$wrongOk $kept $said"

# the result files of this run, kept to be read afterwards (the previous run's copies go first)
$last = Join-Path $root 'test-runs\last'
if (Test-Path $last) { Remove-Item -LiteralPath $last -Recurse -Force -Confirm:$false }
New-Item -ItemType Directory -Force -Path $last | Out-Null
Get-ChildItem -LiteralPath $tmp -Filter *.txt -File -ErrorAction SilentlyContinue | Copy-Item -Destination $last

$left = @(Get-Process ffmpeg -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root*" }).Count
Step 'no engine left running' ($left -eq 0) "$left"
if ((Test-Path $tmp) -and ($tmp -match 'cutter')) { Remove-Item -LiteralPath $tmp -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue }

if ($fail -eq 0) { 'CHECK PASS' } else { "CHECK FAIL ($fail)"; exit 1 }
