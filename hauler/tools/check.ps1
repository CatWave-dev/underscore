# Builds Hauler and runs every test. The last line is CHECK PASS or CHECK FAIL.
#   -NoBuild   test the exe that is already in app\
#   -Other     a throwaway folder on ANOTHER drive (the move tests need two drives). Default: %TEMP%\hauler-test
param([switch]$NoBuild, [string]$Other = (Join-Path $env:TEMP 'hauler-test'))

# every test runs in English unless it says otherwise (docs\FRENCH.md): the French runs set it themselves
$env:UNDERSCORE_LANG = 'en'

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'app\Hauler.exe'
$here = Join-Path $root 'test-tmp'
$docs = Join-Path $root 'docs'
$fail = 0

function Step([string]$name, [bool]$ok, [string]$detail = '') {
    if (-not $ok) { $script:fail++ }
    ('{0}  {1}{2}' -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $name, $(if ($detail) { "   [$detail]" } else { '' }))
}

# removes a test tree; a link (junction) is removed as a link, never entered, and its marks are never touched
function Clear-Tree([string]$p) {
    if (-not (Test-Path -LiteralPath $p)) { return }
    if ([IO.File]::GetAttributes($p) -band [IO.FileAttributes]::ReparsePoint) { [IO.Directory]::Delete($p, $false); return }
    foreach ($d in [IO.Directory]::GetDirectories($p)) {
        if ([IO.File]::GetAttributes($d) -band [IO.FileAttributes]::ReparsePoint) { [IO.Directory]::Delete($d, $false); continue }
        Clear-Tree $d
    }
    foreach ($f in [IO.Directory]::GetFiles($p)) {
        if (-not ([IO.File]::GetAttributes($f) -band [IO.FileAttributes]::ReparsePoint)) { [IO.File]::SetAttributes($f, [IO.FileAttributes]::Normal) }
        [IO.File]::Delete($f)
    }
    [IO.Directory]::Delete($p, $false)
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

New-Item -ItemType Directory -Force -Path $here, $Other, $docs | Out-Null

# 0. the words: every text has French, no clash, nothing in a layout the language part cannot reach (reads the sources only)
$words = & (Join-Path (Split-Path -Parent $root) 'tools\words.ps1') -Tool hauler
$words | Where-Object { $_ -notmatch '^WORDS' }
$wl = @($words)[-1]
Step 'words (French)' ($wl -match '^WORDS PASS') $wl

# 1. the engine
$res = Join-Path $here 'selftest.txt'
Remove-Item $res -ErrorAction SilentlyContinue
$code = Run @('--selftest', "`"$here\engine-a`"", "`"$Other\engine-b`"", "`"$res`"")
$text = if (Test-Path $res) { Get-Content $res } else { @() }
$text | Where-Object { $_ -match '^FAIL' }
Step 'engine self-test' ($code -eq 0 -and ($text -join "`n") -match 'SELFTEST PASS') ($text | Select-Object -Last 1)

# 1b. test switches with wrong arguments: exit 2 at once, no window, nothing written where it was started
$argDir = Join-Path $here 'args'
Clear-Tree $argDir
New-Item -ItemType Directory -Force -Path $argDir | Out-Null
foreach ($bad in @(@('--selftest'), @('--selftest', "`"$argDir\a`""), @('--selftest', "`"$argDir\a`"", "`"$argDir\a`"", "`"$argDir\r.txt`""), @('--uitest', 'x'), @('--shot'), @('--starttest', 'x'))) {
    $p = Start-Process -FilePath $exe -ArgumentList $bad -WorkingDirectory $argDir -PassThru
    $ended = $p.WaitForExit(20000)
    if (-not $ended) { $p.Kill() }
    $left = @(Get-ChildItem -LiteralPath $argDir -Force | Where-Object { $_.Name -ne 'r.txt' })
    Step ("wrong arguments refused: " + ($bad -join ' ')) ($ended -and $p.ExitCode -eq 2 -and $left.Count -eq 0) ("exit " + $(if ($ended) { $p.ExitCode } else { 'none, killed' }))
}

# 1c. a self-test folder that is not a test's: refused, and the other folder is not made either
$b2 = Join-Path $Other 'never-made-b2'
$p = Start-Process -FilePath $exe -ArgumentList @('--selftest', "`"$argDir`"", "`"$b2`"", "`"$argDir\o.txt`"") -WorkingDirectory $argDir -PassThru
$ended = $p.WaitForExit(20000)
if (-not $ended) { $p.Kill() }
Step 'self-test refuses a folder of his and makes nothing' ($ended -and $p.ExitCode -ne 0 -and -not (Test-Path $b2)) ("exit " + $(if ($ended) { $p.ExitCode } else { 'none, killed' }))

# 2. the window, driven through its own buttons (off screen)
#    twice: in English, then in French (the same steps: every text the test expects goes through the language part)
foreach ($lang in 'en', 'fr') {
    $ui = Join-Path $here 'ui'
    Clear-Tree $ui
    Clear-Tree "$Other\ui"
    $src = Join-Path $ui 'src'
    New-Item -ItemType Directory -Force -Path $src | Out-Null
    $buf = New-Object byte[] 6000
    (New-Object Random 1).NextBytes($buf)
    for ($i = 0; $i -lt 5000; $i++) {
        $d = Join-Path $src ('d' + ($i % 40))
        if ($i -lt 40) { [IO.Directory]::CreateDirectory($d) | Out-Null }
        [IO.File]::WriteAllBytes((Join-Path $d "f$i.dat"), $buf)
    }
    foreach ($n in 1..3) { $fs = [IO.File]::Create((Join-Path $src "big$n.bin")); $fs.SetLength(180MB); $fs.Close() }
    $res = Join-Path $here $(if ($lang -eq 'en') { 'uitest.txt' } else { 'uitest-fr.txt' })
    Remove-Item $res -ErrorAction SilentlyContinue
    $env:UNDERSCORE_LANG = $lang
    $code = Run @('--uitest', "`"$ui`"", "`"$Other\ui`"", "`"$res`"")
    $env:UNDERSCORE_LANG = 'en'
    $text = if (Test-Path $res) { Get-Content $res } else { @() }
    $text | Where-Object { $_ -match '^FAIL' }
    Step "window test ($lang)" ($code -eq 0 -and ($text -join "`n") -match 'UITEST PASS') ($text | Select-Object -Last 1)
}

# 2b. the REAL start with many paths, as the right-click menu hands them over (the hub passes them as arguments):
#     timed from outside, from the process start to "shown with its lines and answering". Off screen, never active.
$st = Join-Path $here 'start'
$stFiles = Join-Path $st 'files'
New-Item -ItemType Directory -Force -Path $stFiles | Out-Null
$b100 = New-Object byte[] 100
for ($i = 0; $i -lt 5000; $i++) { [IO.File]::WriteAllBytes((Join-Path $stFiles ('f{0:0000}.txt' -f $i)), $b100) }
foreach ($case in @(@(2000, 3.0), @(5000, 6.0))) {
    $n = $case[0]; $limit = $case[1]
    $list = Join-Path $st "list-$n.txt"
    [IO.File]::WriteAllLines($list, [string[]](0..($n - 1) | ForEach-Object { Join-Path $stFiles ('f{0:0000}.txt' -f $_) }))
    $shown = Join-Path $st "shown-$n.txt"; $res = Join-Path $st "res-$n.txt"
    Remove-Item -LiteralPath $shown, $res -ErrorAction SilentlyContinue
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $exe -ArgumentList @('--starttest', "`"$list`"", "`"$shown`"", "`"$res`"") -PassThru
    while (-not (Test-Path $shown) -and -not $p.HasExited -and $sw.Elapsed.TotalSeconds -lt 60) { Start-Sleep -Milliseconds 20 }
    $secs = $sw.Elapsed.TotalSeconds
    $ended = $p.WaitForExit(60000)
    if (-not $ended) { $p.Kill() }
    $r = @{}
    if (Test-Path $res) { Get-Content $res | ForEach-Object { $kv = $_ -split '=', 2; if ($kv.Count -eq 2) { $r[$kv[0]] = $kv[1] } } }
    $ok = $ended -and (Test-Path $shown) -and $secs -le $limit -and $r['lines'] -eq "$n" -and $r['measured'] -eq "$n" -and [int]$r['peak_mb'] -lt 400 -and [int]$r['worst_answer_ms'] -lt 300
    Step "real start with $n paths: shown and answering within $limit s, under 400 MB" $ok ('{0:0.00} s from outside, {1} MB, answered within {2} ms, {3} lines made' -f $secs, $r['peak_mb'], $r['worst_answer_ms'], $r['lines_made'])
}

# 2c. 30 starts in a row with a few lines: every start has its window and controls within 5 s
$fewList = Join-Path $st 'list-few.txt'
[IO.File]::WriteAllLines($fewList, [string[]](0..2 | ForEach-Object { Join-Path $stFiles ('f{0:0000}.txt' -f $_) }))
$times = @(); $late = 0
for ($k = 1; $k -le 30; $k++) {
    $shown = Join-Path $st "shown-few-$k.txt"; $res = Join-Path $st "res-few-$k.txt"
    Remove-Item -LiteralPath $shown, $res -ErrorAction SilentlyContinue
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $exe -ArgumentList @('--starttest', "`"$fewList`"", "`"$shown`"", "`"$res`"") -PassThru
    while (-not (Test-Path $shown) -and -not $p.HasExited -and $sw.Elapsed.TotalSeconds -lt 30) { Start-Sleep -Milliseconds 20 }
    $t = $sw.Elapsed.TotalSeconds
    if (-not $p.WaitForExit(30000)) { $p.Kill() }
    if (-not (Test-Path $shown) -or $t -gt 5) { $late++ }
    $times += $t
}
$sorted = $times | Sort-Object
Step '30 starts in a row: every one has its controls within 5 s' ($late -eq 0) ('{0} late, fastest {1:0.00} s, slowest {2:0.00} s, middle {3:0.00} s' -f $late, $sorted[0], $sorted[-1], $sorted[15])

# 3. pictures of the window, drawn off screen (look at them: docs\shot-*.png)
#    every picture twice: shot-<state>.png in English, shot-<state>-fr.png in French
foreach ($lang in 'en', 'fr') {
    foreach ($state in 'empty', 'idle', 'running') {
        $png = Join-Path $docs $(if ($lang -eq 'en') { "shot-$state.png" } else { "shot-$state-fr.png" })
        Remove-Item $png -ErrorAction SilentlyContinue
        $env:UNDERSCORE_LANG = $lang
        $code = Run @('--shot', "`"$png`"", $state)
        $env:UNDERSCORE_LANG = 'en'
        Step "picture: $state ($lang)" ($code -eq 0 -and (Test-Path $png) -and (Get-Item $png).Length -gt 15000)
    }
}
# a picture never takes the place of a file that is already there
$his = Join-Path $argDir 'his-photo.png'
[IO.File]::WriteAllText($his, 'his photo')
$code = Run @('--shot', "`"$his`"", 'idle')
Step 'a picture never writes over a file that is there' ($code -eq 2 -and [IO.File]::ReadAllText($his) -eq 'his photo') "exit $code"

# clean up the throwaway folders
foreach ($d in $here, $Other) {
    if ((Test-Path $d) -and ($d -match 'hauler')) { try { Clear-Tree $d } catch { "could not clear $d : $_" } }
}

if ($fail -eq 0) { 'CHECK PASS' } else { "CHECK FAIL ($fail)"; exit 1 }
