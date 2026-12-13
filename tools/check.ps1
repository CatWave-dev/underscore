# Builds Underscore and runs every test. The last line is CHECK PASS or CHECK FAIL.
# Everything runs in a sandbox folder of its own (test-tmp\run-<letters>): the real Start menu, desktop and list of apps
# are never touched, and two checks can run at the same time (each test folder also has its own registry key).
# A test never writes over a file (family rule F8): this script removes its own earlier pictures before it draws them.
#   -NoBuild   test the exe that is already in app\
#   -Other     a throwaway folder on ANOTHER drive (Hauler's move tests need two drives). Default: %TEMP%\hauler-test
param([switch]$NoBuild, [string]$Other = (Join-Path $env:TEMP 'hauler-test'))
# Every test runs in English unless it says otherwise (docs\FRENCH.md); the French runs set 'fr' for themselves.
$env:UNDERSCORE_LANG = 'en'

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'app\Underscore.exe'
$tmpRoot = Join-Path $root 'test-tmp'
$tmp = Join-Path $tmpRoot ('run-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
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
    $text = if (Test-Path $file) { Get-Content $file } else { @() }
    $text | Where-Object { $_ -match '^FAIL' }
    Step $name ($code -eq 0 -and ($text -join "`n") -match $marker) ($text | Select-Object -Last 1)
}

if (-not $NoBuild) {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    # the small helper for the right-click menu is built first: the hub carries it inside
    $menuBuild = & (Join-Path $root 'menu\build.ps1') 2>&1 | ForEach-Object { "$_" }
    Step 'the right-click helper builds' (($menuBuild -join "`n") -match 'MENU BUILD OK') ($menuBuild | Select-Object -Last 1)
    Push-Location (Join-Path $root 'src')
    $out = dotnet build -c Release --nologo -v q 2>&1
    $code = $LASTEXITCODE
    Pop-Location
    $out | Select-String -Pattern ': error|warning CS' | Sort-Object -Unique | Select-Object -First 30
    Step 'build' ($code -eq 0)
    if ($code -ne 0) { 'CHECK FAIL'; exit 1 }
}

# the language part itself (shared\Lang.cs), and the words of the whole family, read from the sources
$langOut = & (Join-Path $root 'shared\test\check.ps1') 2>&1 | ForEach-Object { "$_" }
$env:UNDERSCORE_LANG = 'en'            # (that test clears it for itself)
$langOut | Where-Object { $_ -match '^FAIL' }
Step 'the language part (LANGTEST)' (($langOut -join "`n") -match 'LANGTEST PASS') ($langOut | Select-Object -Last 1)
$wordsOut = & (Join-Path $root 'tools\words.ps1') -Tool hub 2>&1 | ForEach-Object { "$_" }
$wordsOut | Select-Object -SkipLast 1 | Select-Object -First 40
Step 'words: every text of the family has its French, no clash, nothing unused (tools\words.ps1 -Tool hub)' (($wordsOut -join "`n") -match 'WORDS PASS') ($wordsOut | Select-Object -Last 1)

# Our own throwaway folders only. Some tests make names PowerShell cannot delete (a dot or a space at the end, paths
# over 260 letters): what Remove-Item leaves is taken away by cmd through the long form of the path.
function Wipe([string]$d) {
    if (-not ((Test-Path -LiteralPath $d) -and ($d -match 'underscore|hauler'))) { return }
    Remove-Item -LiteralPath $d -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $d) { cmd /c rmdir /s /q "\\?\$d" 2>$null }
}
# The second folder (-Other, on another drive, for Hauler) is somebody's folder: only the part Hauler's own test made
# and marked inside it is ever removed, and the folder itself only when nothing else is in it.
function WipeOther([string]$d) {
    $b = Join-Path $d 'hauler-b'
    if ((Test-Path -LiteralPath $b) -and (Test-Path -LiteralPath (Join-Path $b '.underscore-test'))) { Wipe $b }
    if ((Test-Path -LiteralPath $d) -and @(Get-ChildItem -LiteralPath $d -Force).Count -eq 0) { Remove-Item -LiteralPath $d -Force -Confirm:$false -ErrorAction SilentlyContinue }
}
# the registry key a test folder gets (the same sum as Installer.TestKey)
function TestKey([string]$dir) {
    [uint64]$h = 2166136261
    foreach ($c in ([IO.Path]::GetFullPath($dir).TrimEnd('\').ToLowerInvariant().ToCharArray())) { $h = $h -bxor [uint64][int]$c; $h = ($h * 16777619) % 4294967296 }
    'HKCU:\Software\UnderscoreSelfTest\' + ('{0:x8}' -f $h)
}
$sandboxes = New-Object System.Collections.Generic.List[string]
Wipe $tmp
New-Item -ItemType Directory -Force -Path $tmp, $Other, $docs | Out-Null

# 1. the hub: install, switches, update, uninstall, in a pretend PC
$res = Join-Path $tmp 'hub-selftest.txt'
$sandboxes.Add("$tmp\underscore-sandbox"); $sandboxes.Add("$tmp\underscore-sandbox-ui"); $sandboxes.Add("$tmp\underscore-sandbox-setup")
$code = Run @('--selftest', "`"$tmp\underscore-sandbox`"", "`"$res`"")
Result 'hub self-test (sandbox)' $res $code 'SELFTEST PASS'

# 2. the two windows, off screen: the app (tools + settings) and the setup program (install, update, uninstall)
$res = Join-Path $tmp 'hub-uitest.txt'
$code = Run @('--uitest', "`"$tmp\underscore-sandbox-ui`"", "`"$res`"")
Result 'app window test (sandbox)' $res $code 'UITEST PASS'
$res = Join-Path $tmp 'setup-uitest.txt'
$code = Run @('--uitest-setup', "`"$tmp\underscore-sandbox-setup`"", "`"$res`"")
Result 'setup window test (sandbox)' $res $code 'UITEST PASS'

# 3. the tools' OWN tests, run through the hub exe (same code, one program)
$res = Join-Path $tmp 'hauler-selftest.txt'
$code = Run @('--tool', 'hauler', '--selftest', "`"$tmp\hauler-a`"", "`"$Other\hauler-b`"", "`"$res`"")
Result 'Hauler self-test, through the hub' $res $code 'SELFTEST PASS'
$res = Join-Path $tmp 'sizer-selftest.txt'
$code = Run @('--tool', 'sizer', '--selftest', "`"$tmp\sizer-engine`"", "`"$res`"")
Result 'Sizer self-test, through the hub' $res $code 'SELFTEST PASS'
$res = Join-Path $tmp 'sizer-uitest.txt'
$code = Run @('--tool', 'sizer', '--uitest', "`"$tmp\sizer-ui`"", "`"$res`"")
Result 'Sizer window test, through the hub' $res $code 'UITEST PASS'
$res = Join-Path $tmp 'morpher-selftest.txt'
$code = Run @('--tool', 'morpher', '--selftest', "`"$tmp\morpher-engine`"", "`"$res`"")
Result 'Morpher self-test (real conversions), through the hub' $res $code 'SELFTEST PASS'
$res = Join-Path $tmp 'morpher-uitest.txt'
$code = Run @('--tool', 'morpher', '--uitest', "`"$tmp\morpher-ui`"", "`"$res`"")
Result 'Morpher window test, through the hub' $res $code 'UITEST PASS'
$res = Join-Path $tmp 'squeezer-selftest.txt'
$code = Run @('--tool', 'squeezer', '--selftest', "`"$tmp\squeezer-engine`"", "`"$res`"")
Result 'Squeezer self-test (real archives), through the hub' $res $code 'SELFTEST PASS'
$res = Join-Path $tmp 'squeezer-uitest.txt'
$code = Run @('--tool', 'squeezer', '--uitest', "`"$tmp\squeezer-ui`"", "`"$res`"")
Result 'Squeezer window test, through the hub' $res $code 'UITEST PASS'
$res = Join-Path $tmp 'cutter-selftest.txt'
$code = Run @('--tool', 'cutter', '--selftest', "`"$tmp\cutter-engine`"", "`"$res`"")
Result 'Cutter self-test (real renders), through the hub' $res $code 'SELFTEST PASS'
$res = Join-Path $tmp 'cutter-uitest.txt'
$code = Run @('--tool', 'cutter', '--uitest', "`"$tmp\cutter-ui`"", "`"$res`"")
Result 'Cutter window test, through the hub' $res $code 'UITEST PASS'
$res = Join-Path $tmp 'cutter-playtest.txt'
$code = Run @('--tool', 'cutter', '--playtest', "`"$tmp\cutter-play`"", "`"$res`"")
Result 'Cutter play test (the real player), through the hub' $res $code 'PLAYTEST PASS'
$res = Join-Path $tmp 'renamer-selftest.txt'
$code = Run @('--tool', 'renamer', '--selftest', "`"$tmp\renamer-engine`"", "`"$res`"")
Result 'Renamer self-test (real files renamed), through the hub' $res $code 'SELFTEST PASS'
$res = Join-Path $tmp 'renamer-uitest.txt'
$code = Run @('--tool', 'renamer', '--uitest', "`"$tmp\renamer-ui`"", "`"$res`"")
Result 'Renamer window test, through the hub' $res $code 'UITEST PASS'
$res = Join-Path $tmp 'finder-selftest.txt'
$code = Run @('--tool', 'finder', '--selftest', "`"$tmp\finder-engine`"", "`"$res`"")
Result 'Finder self-test, through the hub' $res $code 'SELFTEST PASS'
$res = Join-Path $tmp 'finder-uitest.txt'
$code = Run @('--tool', 'finder', '--uitest', "`"$tmp\finder-ui`"", "`"$res`"")
Result 'Finder window test, through the hub' $res $code 'UITEST PASS'
$res = Join-Path $tmp 'caster-selftest.txt'
$code = Run @('--tool', 'caster', '--selftest', "`"$tmp\caster-engine`"", "`"$res`"")
Result 'Caster self-test (layouts, the real screen capture), through the hub' $res $code 'SELFTEST PASS'
$res = Join-Path $tmp 'caster-uitest.txt'
$code = Run @('--tool', 'caster', '--uitest', "`"$tmp\caster-ui`"", "`"$res`"")
Result 'Caster window test, through the hub' $res $code 'UITEST PASS'
# the window tests a second time, in French (their own result files): the same steps, the words through Lang
$env:UNDERSCORE_LANG = 'fr'
$sandboxes.Add("$tmp\underscore-sandbox-ui-fr"); $sandboxes.Add("$tmp\underscore-sandbox-setup-fr")
$res = Join-Path $tmp 'hub-uitest-fr.txt'
$code = Run @('--uitest', "`"$tmp\underscore-sandbox-ui-fr`"", "`"$res`"")
Result 'app window test, in French (sandbox)' $res $code 'UITEST PASS'
$res = Join-Path $tmp 'setup-uitest-fr.txt'
$code = Run @('--uitest-setup', "`"$tmp\underscore-sandbox-setup-fr`"", "`"$res`"")
Result 'setup window test, in French (sandbox)' $res $code 'UITEST PASS'
foreach ($t in 'sizer', 'morpher', 'squeezer', 'cutter', 'renamer', 'finder', 'caster') {
    $res = Join-Path $tmp "$t-uitest-fr.txt"
    $code = Run @('--tool', $t, '--uitest', "`"$tmp\$t-ui-fr`"", "`"$res`"")
    Result "$t window test, in French, through the hub" $res $code 'UITEST PASS'
}
$env:UNDERSCORE_LANG = 'en'

$menuOut = & (Join-Path (Split-Path -Parent $PSScriptRoot) 'menu\test.ps1') 2>&1 | ForEach-Object { "$_" }
$menuOut | Where-Object { $_ -match '^FAIL' }
Step 'the right-click helper: many copies started at once end as one launch with every path' (($menuOut -join "`n") -match 'MENU TEST PASS') ($menuOut | Select-Object -Last 1)
$res = Join-Path $tmp 'wheel-test.txt'
$code = Run @('--wheel-test', "`"$tmp\wheel-test`"", "`"$res`"")
Result 'the wheel (what it offers, staying on a slice, its quick actions for real, its background part)' $res $code 'WHEELTEST PASS'
$wheelDocs = Join-Path (Split-Path -Parent $docs) 'wheel\docs'
New-Item -ItemType Directory -Force -Path $wheelDocs | Out-Null
foreach ($state in 'first', 'second', 'convert', 'move', 'result', 'working') {
    $shot = Join-Path $wheelDocs "shot-$state.png"
    Remove-Item $shot -ErrorAction SilentlyContinue
    $code = Run @('--wheel-shot', "`"$shot`"", $state)
    Step "picture: wheel $state" ($code -eq 0 -and (Test-Path $shot) -and (Get-Item $shot).Length -gt 5000)
}
$png = Join-Path $tmp 'hauler-window.png'
$code = Run @('--tool', 'hauler', '--shot', "`"$png`"", 'running')
Step 'Hauler window draws, through the hub' ($code -eq 0 -and (Test-Path $png) -and (Get-Item $png).Length -gt 15000)

# 4. pictures (look at them: docs\shot-*.png): the setup program's pages, then the app's two pages
foreach ($old in 'fresh', 'installed') { Remove-Item (Join-Path $docs "shot-$old.png") -ErrorAction SilentlyContinue }   # v0.1 pictures
foreach ($lang in 'en', 'fr') {
    $env:UNDERSCORE_LANG = $lang
    $tail = if ($lang -eq 'fr') { '-fr' } else { '' }
    foreach ($state in 'setup', 'setup-done', 'setup-update', 'setup-remove', 'tools', 'settings') {
        $png = Join-Path $docs "shot-$state$tail.png"
        Remove-Item $png -ErrorAction SilentlyContinue
        $sandboxes.Add("$tmp\underscore-shot-$state$tail")
        $code = Run @('--shot', "`"$tmp\underscore-shot-$state$tail`"", "`"$png`"", $state)
        Step "picture: $state$tail" ($code -eq 0 -and (Test-Path $png) -and (Get-Item $png).Length -gt 15000)
    }
}
$env:UNDERSCORE_LANG = 'en'

Wipe $tmp
if ((Test-Path -LiteralPath $tmpRoot) -and @(Get-ChildItem -LiteralPath $tmpRoot -Force).Count -eq 0) { Remove-Item -LiteralPath $tmpRoot -Force -Confirm:$false -ErrorAction SilentlyContinue }
WipeOther $Other
# only engines started from the hub's own build folder: another tool's test or the user's own job may be running one too
$engines = @(Get-Process ffmpeg, 7zr -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root\app\*" }).Count
Step 'no engine (ffmpeg, 7-Zip) left running' ($engines -eq 0) "$engines"
# only this run's own keys (another check running at the same time keeps its own)
$left = @($sandboxes | Where-Object { Test-Path (TestKey $_) })
Step 'no test key of this run left in the registry' ($left.Count -eq 0) ($left -join ' ')

if ($fail -eq 0) { 'CHECK PASS' } else { "CHECK FAIL ($fail)"; exit 1 }
