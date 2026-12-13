# Builds Morpher and runs every test. The last line is CHECK PASS or CHECK FAIL.
# Everything happens in test-tmp (wiped before and after). The tests make their own sample files with the engine.
#   -NoBuild   test the exe that is already in app\
param([switch]$NoBuild)

# every program this script starts speaks English unless a step says otherwise (docs\FRENCH.md)
$env:UNDERSCORE_LANG = 'en'

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'app\Morpher.exe'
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

if ((Test-Path $tmp) -and ($tmp -match 'morpher')) { Remove-Item -LiteralPath $tmp -Recurse -Force -Confirm:$false }
New-Item -ItemType Directory -Force -Path $tmp, $docs | Out-Null

# 1. the engine: real conversions to every format of the table
$res = Join-Path $tmp 'selftest.txt'
$code = Run @('--selftest', "`"$tmp\morpher-engine`"", "`"$res`"")
Result 'engine self-test (real conversions)' $res $code 'SELFTEST PASS'

# 1b. the words: every text has its French, no table line unused, no clash (reads the sources only)
$words = & (Join-Path (Split-Path -Parent $root) 'tools\words.ps1') -Tool morpher
$words | Where-Object { $_ -notmatch '^WORDS' } | Select-Object -First 20
Step 'words (every text in every language)' (($words | Select-Object -Last 1) -match '^WORDS PASS') ($words | Select-Object -Last 1)

# 2. the window, driven through its own handlers (off screen), with real conversions: in English, then in French
$res = Join-Path $tmp 'uitest.txt'
$code = Run @('--uitest', "`"$tmp\morpher-ui`"", "`"$res`"")
Result 'window test' $res $code 'UITEST PASS'
$env:UNDERSCORE_LANG = 'fr'
$res = Join-Path $tmp 'uitest-fr.txt'
$code = Run @('--uitest', "`"$tmp\morpher-ui-fr`"", "`"$res`"")
$env:UNDERSCORE_LANG = 'en'
Result 'window test in French' $res $code 'UITEST PASS'

# 3. one conversion without a window (the --convert mode)
$src = Join-Path $tmp 'headless.wav'
& (Join-Path $root 'app\engines\ffmpeg-9.1\ffmpeg.exe') -hide_banner -loglevel error -y -f lavfi -i 'sine=frequency=500:duration=1' $src
$res = Join-Path $tmp 'headless.txt'
$code = Run @('--convert', 'mp3', "`"$src`"", "`"$tmp\headless-out`"", "`"$res`"")
Step 'conversion without a window' ($code -eq 0 -and (Test-Path "$tmp\headless-out\headless.mp3")) ((Get-Content $res -ErrorAction SilentlyContinue) -join ' | ')

# 3b. a test mode with too few arguments: it says how it is used and ends with an error (never a window that waits)
$p = Start-Process -FilePath $exe -ArgumentList @('--convert', 'mp3', "`"$src`"") -PassThru
$ended = $p.WaitForExit(30000)
if (-not $ended) { try { $p.Kill() } catch { } }
Step 'too few arguments: ends at once with an error, no window' ($ended -and $p.ExitCode -ne 0) "ended $ended, code $(if ($ended) { $p.ExitCode } else { '-' })"

# 3c. a wrong call naming an EXISTING .txt as its last argument: that file is never overwritten; a new one gets the usage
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

# 4. pictures of the window, drawn off screen with made-up files (look at them: docs\shot-*.png)
foreach ($lang in 'en', 'fr') {
    $env:UNDERSCORE_LANG = $lang
    foreach ($state in 'empty', 'ready', 'running', 'done', 'picker', 'limits') {
        $png = Join-Path $docs ("shot-$state" + $(if ($lang -eq 'fr') { '-fr' } else { '' }) + '.png')
        Remove-Item $png -ErrorAction SilentlyContinue
        $code = Run @('--shot', "`"$png`"", $state)
        Step "picture: $state ($lang)" ($code -eq 0 -and (Test-Path $png) -and (Get-Item $png).Length -gt 15000)
    }
}
$env:UNDERSCORE_LANG = 'en'

# 5. a test never writes over an existing output file: refused with code 2, the file untouched
$exists = Join-Path $tmp 'exists.png'
[IO.File]::WriteAllText($exists, 'not a picture of the window')
$code = Run @('--shot', "`"$exists`"", 'empty')
Step 'a test output that already exists is never written over (code 2)' ($code -eq 2 -and [IO.File]::ReadAllText($exists) -eq 'not a picture of the window') "code $code"

$left = @(Get-Process ffmpeg -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root*" }).Count
Step 'no engine left running' ($left -eq 0) "$left"
if ((Test-Path $tmp) -and ($tmp -match 'morpher')) { Remove-Item -LiteralPath $tmp -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue }

if ($fail -eq 0) { 'CHECK PASS' } else { "CHECK FAIL ($fail)"; exit 1 }
