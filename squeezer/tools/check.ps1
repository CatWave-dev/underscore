# Builds Squeezer and runs every test. The last line is CHECK PASS or CHECK FAIL.
# Everything happens in test-tmp (wiped before and after). The tests make their own folders and files.
#   -NoBuild   test the exe that is already in app\
param([switch]$NoBuild)

$env:UNDERSCORE_LANG = 'en'          # every program started here runs in English, unless a step says French
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'app\Squeezer.exe'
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

# 0. the words: every shown text has French, no table line unused, no clash (reads the sources, runs nothing)
$words = & (Join-Path (Split-Path -Parent $root) 'tools\words.ps1') -Tool squeezer 2>&1
$words | Where-Object { $_ -notmatch '^WORDS' } | Select-Object -First 20
Step 'words (English and French)' ([string]($words | Select-Object -Last 1) -match '^WORDS PASS') ([string]($words | Select-Object -Last 1))

# rmdir /s never goes through a link or junction (it removes the link itself)
function Wipe([string]$dir) { if ((Test-Path -LiteralPath $dir) -and ($dir -match 'squeezer')) { cmd /c rmdir /s /q "$dir" } }
Wipe $tmp
New-Item -ItemType Directory -Force -Path $tmp, $docs | Out-Null

# 1. the engine: real folders packed, opened again, compared file by file; media made smaller
$res = Join-Path $tmp 'selftest.txt'
$code = Run @('--selftest', "`"$tmp\squeezer-engine`"", "`"$res`"")
Result 'engine self-test (real archives)' $res $code 'SELFTEST PASS'

# 2. the window, driven through its own handlers (off screen), with real folders and files
$res = Join-Path $tmp 'uitest.txt'
$code = Run @('--uitest', "`"$tmp\squeezer-ui`"", "`"$res`"")
Result 'window test' $res $code 'UITEST PASS'

# 2a. the same window test in French: the same steps, the texts through the language part
$env:UNDERSCORE_LANG = 'fr'
$res = Join-Path $tmp 'uitest-fr.txt'
$code = Run @('--uitest', "`"$tmp\squeezer-ui-fr`"", "`"$res`"")
$env:UNDERSCORE_LANG = 'en'
Result 'window test, in French' $res $code 'UITEST PASS'

# 2b. a wrong call naming an EXISTING .txt as its last argument: that file is never overwritten; a new one gets the usage
$kept = Join-Path $tmp 'kept.txt'
[IO.File]::WriteAllText($kept, 'his own words')
$p = Start-Process -FilePath $exe -ArgumentList @('--selftest', "`"$tmp\w1`"", "`"$tmp\w2`"", "`"$kept`"") -PassThru
$ended1 = $p.WaitForExit(30000); if (-not $ended1) { try { $p.Kill() } catch { } }; $code1 = if ($ended1) { $p.ExitCode } else { -1 }
$fresh = Join-Path $tmp 'fresh.txt'
$p = Start-Process -FilePath $exe -ArgumentList @('--selftest', "`"$tmp\w1`"", "`"$tmp\w2`"", "`"$fresh`"") -PassThru
$ended2 = $p.WaitForExit(30000); if (-not $ended2) { try { $p.Kill() } catch { } }; $code2 = if ($ended2) { $p.ExitCode } else { -1 }
$same = [IO.File]::ReadAllText($kept) -eq 'his own words'
$usage = (Test-Path $fresh) -and ((Get-Content $fresh -Raw) -match 'usage')
Step 'wrong arguments: an existing .txt is left untouched, a new one gets the usage (code 2)' ($code1 -eq 2 -and $code2 -eq 2 -and $same -and $usage) "codes $code1/$code2, untouched $same, usage $usage"

# 2c. a test's output never replaces a file that is there (F8): exit 2, the file untouched
$taken = Join-Path $tmp 'taken.txt'
[IO.File]::WriteAllText($taken, 'not to be replaced')
$p = Start-Process -FilePath $exe -ArgumentList @('--selftest', "`"$tmp\w3`"", "`"$taken`"") -PassThru
$ended3 = $p.WaitForExit(30000); if (-not $ended3) { try { $p.Kill() } catch { } }
$takenPng = Join-Path $tmp 'taken.png'
[IO.File]::WriteAllText($takenPng, 'not a picture')
$p2 = Start-Process -FilePath $exe -ArgumentList @('--shot', "`"$takenPng`"", 'ready') -PassThru
$ended4 = $p2.WaitForExit(30000); if (-not $ended4) { try { $p2.Kill() } catch { } }
$kept3 = ([IO.File]::ReadAllText($taken) -eq 'not to be replaced') -and ([IO.File]::ReadAllText($takenPng) -eq 'not a picture')
Step 'a test never writes over an existing output (selftest, shot): code 2, file untouched' ($ended3 -and $ended4 -and $p.ExitCode -eq 2 -and $p2.ExitCode -eq 2 -and $kept3) "codes $($p.ExitCode)/$($p2.ExitCode), untouched $kept3"

# 3. pictures of the window, drawn off screen with made-up lines (look at them: docs\shot-*.png)
foreach ($lang in 'en', 'fr') {
    $env:UNDERSCORE_LANG = $lang
    $end = if ($lang -eq 'fr') { '-fr' } else { '' }
    foreach ($state in 'empty', 'ready', 'running', 'done', 'picker') {
        $png = Join-Path $docs "shot-$state$end.png"
        Remove-Item $png -ErrorAction SilentlyContinue
        $code = Run @('--shot', "`"$png`"", $state)
        Step "picture: $state$end" ($code -eq 0 -and (Test-Path $png) -and (Get-Item $png).Length -gt 15000)
    }
}
$env:UNDERSCORE_LANG = 'en'

$left = @(Get-Process 7zr, ffmpeg -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root*" }).Count
Step 'no engine left running' ($left -eq 0) "$left"
Wipe $tmp

if ($fail -eq 0) { 'CHECK PASS' } else { "CHECK FAIL ($fail)"; exit 1 }
