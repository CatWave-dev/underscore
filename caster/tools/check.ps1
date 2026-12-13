# Builds Caster and runs every test. The last line is CHECK PASS or CHECK FAIL (n).
# Everything happens in test-tmp (wiped before and after). The tests make their own folders.
# The window test opens the control window OFF SCREEN and the stream window where it always is (off every screen),
# captures the real screens (pictures stay on the graphics card), and for about 2 seconds puts the stream window at the
# bottom of the pile on a screen that is not the main one (to see that it stays clean there too).
#   -NoBuild   test the exe that is already there
#   -Exe <path to Caster.exe>   build into that exe's folder and test that copy (e.g. app-next\Caster.exe while he has
#              app\Caster.exe open: a running exe cannot be overwritten, and his Caster is never touched)
#   the soak test lasts CASTER_SOAK seconds (30 by default; 300 for the long one by hand)
param([switch]$NoBuild, [string]$Exe = '')

# every test runs in English unless it says otherwise (the window test and the pictures run a second time in French)
$env:UNDERSCORE_LANG = 'en'

$root = Split-Path -Parent $PSScriptRoot
$exe = if ($Exe) { [IO.Path]::GetFullPath($(if ([IO.Path]::IsPathRooted($Exe)) { $Exe } else { Join-Path $root $Exe })) } else { Join-Path $root 'app\Caster.exe' }
$outDir = Split-Path -Parent $exe
$tmp = Join-Path $root 'test-tmp'
$docs = Join-Path $root 'docs'
$fail = 0
# a Caster the user has open while this runs (he may be trying it) is his: it is never counted or touched
$his = @(Get-Process Caster -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })

function Step([string]$name, [bool]$ok, [string]$detail = '') {
    if (-not $ok) { $script:fail++ }
    ('{0}  {1}{2}' -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $name, $(if ($detail) { "   [$detail]" } else { '' }))
}

function Run([string[]]$arguments) {
    $p = Start-Process -FilePath $exe -ArgumentList $arguments -PassThru
    if (-not $p.WaitForExit(240000)) { try { $p.Kill() } catch { }; return -1 }      # only the process this script started
    $p.ExitCode
}

function Result([string]$name, [string]$file, [int]$code, [string]$marker) {
    $text = if (Test-Path $file) { Get-Content $file -Encoding UTF8 } else { @() }
    $text | Where-Object { $_ -match '^(FAIL|SKIP|INFO)' }
    Step $name ($code -eq 0 -and ($text -join "`n") -match $marker) ($text | Select-Object -Last 1)
}

if (-not $NoBuild) {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    Push-Location (Join-Path $root 'src')
    $out = dotnet build -c Release --nologo -v q -o "$outDir" 2>&1
    $code = $LASTEXITCODE
    Pop-Location
    $out | Select-String -Pattern ': error|warning CS' | Sort-Object -Unique | Select-Object -First 30
    Step 'build' ($code -eq 0)
    if ($code -ne 0) { 'CHECK FAIL (1)'; exit 1 }
}

if ((Test-Path $tmp) -and ($tmp -match 'caster')) { Remove-Item -LiteralPath $tmp -Recurse -Force -Confirm:$false }
New-Item -ItemType Directory -Force -Path $tmp, $docs | Out-Null

# 0. the words (reads the sources, runs nothing): every text has French, no unused or clashing pair
$words = & (Join-Path (Split-Path -Parent $root) 'tools\words.ps1') -Tool caster 2>&1
$words | Where-Object { $_ -notmatch '^WORDS' }
Step "words: $(($words | Select-Object -Last 1))" ((($words | Select-Object -Last 1) -as [string]) -match '^WORDS PASS')

# 1. the layout maths, the settings, the real capture of every screen (headless)
$res = Join-Path $tmp 'selftest.txt'
$code = Run @('--selftest', "`"$tmp\caster-self`"", "`"$res`"")
Result 'self-test (layout maths, settings, the real capture)' $res $code 'SELFTEST PASS'

# 2. the window, driven through its own handlers (off screen), with the real screens
$res = Join-Path $tmp 'uitest.txt'
$code = Run @('--uitest', "`"$tmp\caster-ui`"", "`"$res`"")
Result 'window test (the stream window and its cleanness, the preview and its overlay, views, follow, switch time, smoothness, soak, keys, hidden screens, the x)' $res $code 'UITEST PASS'

# 2b. the same window test in French (its own result file): every text it expects goes through the language part
$env:UNDERSCORE_LANG = 'fr'
$res = Join-Path $tmp 'uitest-fr.txt'
$code = Run @('--uitest', "`"$tmp\caster-ui-fr`"", "`"$res`"")
$env:UNDERSCORE_LANG = 'en'
Result 'window test in French (the same steps)' $res $code 'UITEST PASS'

# 3. pictures of the window, drawn off screen with MADE-UP tiles (look at them: docs\shot-*.png, in French docs\shot-*-fr.png)
foreach ($lang in 'en', 'fr') {
    $env:UNDERSCORE_LANG = $lang
    $end = if ($lang -eq 'en') { '' } else { "-$lang" }
    foreach ($state in 'all', 'one', 'follow', 'big', 'arrange') {
        $png = Join-Path $docs "shot-$state$end.png"
        Remove-Item $png -ErrorAction SilentlyContinue
        $code = Run @('--shot', "`"$png`"", $state)
        Step "picture: $state$end" ($code -eq 0 -and (Test-Path $png) -and (Get-Item $png).Length -gt 15000)
    }
}
$env:UNDERSCORE_LANG = 'en'

# 4. F8: a test never writes over a file that is there already (exit 2), and the file stays as it was
$keep = Join-Path $tmp 'keep.txt'
[IO.File]::WriteAllText($keep, 'not a test result')
$p = Start-Process -FilePath $exe -ArgumentList @('--selftest', "`"$tmp\caster-f8`"", "`"$keep`"") -Wait -PassThru
$p2 = Start-Process -FilePath $exe -ArgumentList @('--shot', "`"$keep`"", 'all') -Wait -PassThru
Step 'a test never writes over a file that is there already (self-test result, picture): exit 2, the file untouched' ($p.ExitCode -eq 2 -and $p2.ExitCode -eq 2 -and [IO.File]::ReadAllText($keep) -eq 'not a test result') "$($p.ExitCode) $($p2.ExitCode)"

# 5. a test mode with the wrong arguments says how it is used and opens no window
$p = Start-Process -FilePath $exe -ArgumentList @('--uitest') -Wait -PassThru
Step 'wrong arguments: a usage line, exit code 2' ($p.ExitCode -eq 2) "$($p.ExitCode)"
# ... and it never overwrites a file of his named as the result file; a new one gets the usage line
$notes = Join-Path $tmp 'his notes.txt'
[IO.File]::WriteAllText($notes, 'his own text')
$p = Start-Process -FilePath $exe -ArgumentList @('--uitest', "`"$notes`"") -Wait -PassThru
$fresh = Join-Path $tmp 'usage.txt'
$p2 = Start-Process -FilePath $exe -ArgumentList @('--uitest', "`"$fresh`"") -Wait -PassThru
Step 'wrong arguments naming an existing file: that file is left as it was (a new file gets the usage line)' ($p.ExitCode -eq 2 -and [IO.File]::ReadAllText($notes) -eq 'his own text' -and $p2.ExitCode -eq 2 -and (Test-Path $fresh) -and (Get-Content $fresh -Raw) -match 'usage') "$([IO.File]::ReadAllText($notes))"
# a work folder that is a link (junction) is refused, nothing behind it touched
$target = Join-Path $tmp 'behind-the-link'
New-Item -ItemType Directory -Force -Path $target | Out-Null
[IO.File]::WriteAllText((Join-Path $target 'keep.txt'), 'keep')
$link = Join-Path $tmp 'a-link'
cmd /c mklink /J "$link" "$target" | Out-Null
$res = Join-Path $tmp 'link-result.txt'
$code = Run @('--selftest', "`"$link`"", "`"$res`"")
$refused = (Test-Path $res) -and ((Get-Content $res -Raw) -match 'REFUSED') -and (Test-Path (Join-Path $target 'keep.txt'))
Step 'a self-test folder that is a link (junction): refused, nothing behind it touched' ($code -ne 0 -and $refused) "$code"
cmd /c rmdir "$link" | Out-Null
Start-Sleep -Milliseconds 300
$left = @(Get-Process Caster -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root*" -and $his -notcontains $_.Id }).Count
Step 'nothing left running' ($left -eq 0) "$left"
Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint id);'
$stray = 0; $h = [IntPtr]::Zero
for ($i = 0; $i -lt 200; $i++) {
    $h = [W.U]::FindWindowEx([IntPtr]::Zero, $h, [NullString]::Value, "caster $([char]0xB7) stream")
    if ($h -eq [IntPtr]::Zero) { break }
    $owner = 0; [void][W.U]::GetWindowThreadProcessId($h, [ref]$owner)
    if ($his -notcontains [int]$owner) { $stray++ }
}
Step 'no stray stream window after the tests (one of a Caster the user has open is his)' ($stray -eq 0) "$stray"
if ((Test-Path $tmp) -and ($tmp -match 'caster')) { Remove-Item -LiteralPath $tmp -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue }

if ($fail -eq 0) { 'CHECK PASS' } else { "CHECK FAIL ($fail)"; exit 1 }
