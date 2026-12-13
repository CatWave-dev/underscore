# Tests the right-click helper for real, without Explorer and without starting Underscore:
# many copies are started at the same moment (as Explorer does for a selection of many files) and must end as ONE
# launch that holds every path. UNDERSCORE_MENU_DRY makes the helper write what it would start instead of starting it,
# and gives it names of its own, so a real right-click during this test never mixes with it.
# A step only counts when EVERY helper it started has ended by itself (a late one is a failure, and is then stopped).
# Prints PASS / FAIL lines and ends with MENU TEST PASS or MENU TEST FAIL.
# Only the helpers THIS test started are counted or stopped (the owner's own right-clicks may run at the same moment).
#   -Thousand   also the load test: 1,000 helpers at once (about a minute; keep it for a quiet PC)
param([switch]$Thousand)
$here = $PSScriptRoot
$exe = Join-Path $here 'bin\UnderscoreMenu.exe'
$fail = 0
function Step([string]$name, [bool]$ok, [string]$detail = '') {
    if (-not $ok) { $script:fail++ }
    ('{0}  {1}{2}' -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $name, $(if ($detail) { "   [$detail]" } else { '' }))
}
$script:mine = New-Object System.Collections.Generic.List[System.Diagnostics.Process]
function Burst([string]$tool, [string[]]$paths, [string]$dry) {
    $env:UNDERSCORE_MENU_DRY = $dry
    $procs = foreach ($p in $paths) { Start-Process -FilePath $exe -ArgumentList @($tool, "`"$p`"") -PassThru -WindowStyle Hidden }
    $env:UNDERSCORE_MENU_DRY = $null
    foreach ($x in $procs) { $script:mine.Add($x) }
    $procs
}
# many at once, faster than Start-Process (for the load test)
function Flood([string]$tool, [string[]]$paths, [string]$dry) {
    $env:UNDERSCORE_MENU_DRY = $dry
    $procs = foreach ($p in $paths) {
        $si = New-Object System.Diagnostics.ProcessStartInfo($exe, ($tool + ' "' + $p + '"'))
        $si.UseShellExecute = $false; $si.CreateNoWindow = $true
        [System.Diagnostics.Process]::Start($si)
    }
    $env:UNDERSCORE_MENU_DRY = $null
    foreach ($x in $procs) { $script:mine.Add($x) }
    $procs
}
function AllPaths($l) { $got = New-Object System.Collections.Generic.List[string]; foreach ($x in $l) { foreach ($q in $x.Paths) { $got.Add($q) } }; ,$got }
# true = every helper ended by itself in time (a late one is stopped: only helpers this test started)
function Ended($procs, [int]$seconds) {
    $procs | Wait-Process -Timeout $seconds -ErrorAction SilentlyContinue
    $late = @($procs | Where-Object { -not $_.HasExited })
    foreach ($x in $late) { try { $x.Kill() } catch { } }
    $late.Count -eq 0
}
function Launches([string]$dry) {
    $out = @(); $cur = $null
    if (Test-Path $dry) { foreach ($l in (Get-Content $dry -Encoding UTF8)) { if ($l -match '^LAUNCH (\w+) (\d+)$') { $cur = [pscustomobject]@{ Tool = $Matches[1]; Count = [int]$Matches[2]; Paths = New-Object System.Collections.Generic.List[string] }; $out += $cur } elseif ($cur -and $l.Length -gt 0) { $cur.Paths.Add($l) } } }
    ,$out
}
# the letters the helper adds to its names for a test (the same sum as in Stub.cs)
function Mark([string]$text) {
    [uint64]$h = 2166136261
    foreach ($c in $text.ToLowerInvariant().ToCharArray()) { $h = $h -bxor [uint64][int]$c; $h = ($h * 16777619) % 4294967296 }
    '{0:x8}' -f $h
}
if (-not (Test-Path $exe)) { 'FAIL  the helper is not built (run build.ps1)'; 'MENU TEST FAIL'; exit 1 }
$tmp = Join-Path $env:TEMP ('underscore-menu-test-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null

# 1. one file: one launch with that file
$dry = Join-Path $tmp 'one.txt'
$p = Burst 'renamer' @('C:\some folder\a file.jpg') $dry
$ended = Ended $p 30
$l = Launches $dry
Step 'one file: one launch, with that file' ($ended -and $l.Count -eq 1 -and $l[0].Tool -eq 'renamer' -and $l[0].Count -eq 1 -and $l[0].Paths[0] -eq 'C:\some folder\a file.jpg') "$($l.Count) launches, all ended: $ended"

# 2. sixty files at the same moment: still one launch, with all sixty (odd names included)
$dry = Join-Path $tmp 'many.txt'
$paths = 1..58 | ForEach-Object { "D:\Photos\2024 summer\IMG_$($_ + 2040).JPG" }
$paths += ('D:\Photos\' + [char]0xE9 + 't' + [char]0xE9 + ' ' + [char]0xE0 + ' la plage (1) & co.png')      # accents written as codes: this script has no byte-order mark
$paths += 'D:\Photos\a folder\'
$t = [Diagnostics.Stopwatch]::StartNew()
$p = Burst 'renamer' $paths $dry
$ended = Ended $p 60
$ms = $t.ElapsedMilliseconds
$l = Launches $dry
$all = if ($l.Count -ge 1) { @($paths | Where-Object { -not $l[0].Paths.Contains($_) }).Count -eq 0 } else { $false }
$missing = if ($l.Count -ge 1) { @($paths | Where-Object { -not $l[0].Paths.Contains($_) }) -join ' | ' } else { '' }
Step 'sixty files selected: ONE launch that holds all sixty, each once (accents, &, a folder ending in a backslash)' ($ended -and $l.Count -eq 1 -and $l[0].Count -eq 60 -and $l[0].Paths.Count -eq 60 -and $all) "$($l.Count) launches, $(if ($l.Count) { $l[0].Count }) paths, $ms ms, all ended: $ended  $missing"

# 3. two different commands at the same time do not mix
$dry = Join-Path $tmp 'two.txt'
$p = @(Burst 'renamer' @('C:\x\1.txt', 'C:\x\2.txt', 'C:\x\3.txt') $dry) + @(Burst 'squeezer' @('C:\y\a.bin', 'C:\y\b.bin') $dry)
$ended = Ended $p 60
$l = Launches $dry
$r = @($l | Where-Object Tool -eq 'renamer'); $s = @($l | Where-Object Tool -eq 'squeezer')
Step 'two commands at once stay apart: each tool gets its own files' ($ended -and $l.Count -eq 2 -and $r.Count -eq 1 -and $s.Count -eq 1 -and $r[0].Count -eq 3 -and $s[0].Count -eq 2) "$($l.Count) launches, all ended: $ended"

# 4. a second selection right after the first is a launch of its own
$dry = Join-Path $tmp 'again.txt'
$p = Burst 'hauler' @('C:\a\1', 'C:\a\2') $dry
$ended = Ended $p 30
$p = Burst 'hauler' @('C:\b\3') $dry
$ended = (Ended $p 30) -and $ended
$l = Launches $dry
Step 'the next selection is a launch of its own' ($ended -and $l.Count -eq 2 -and $l[0].Count -eq 2 -and $l[1].Count -eq 1 -and $l[1].Paths[0] -eq 'C:\b\3') "$($l.Count) launches, all ended: $ended"

# 5. names are handed over exactly: a space at the end stays, and two names that differ only in capitals are two
$dry = Join-Path $tmp 'exact.txt'
$paths = @('C:\x\ends with a space ', 'C:\x\dot and space. ', 'C:\x\folder with a space \', 'C:\x\same.txt', 'C:\x\SAME.txt', 'C:\x\100% & more ^ (1)!.txt')
$p = Burst 'renamer' $paths $dry
$ended = Ended $p 60
$l = Launches $dry
$missing = if ($l.Count -ge 1) { @($paths | Where-Object { -not $l[0].Paths.Contains($_) } | ForEach-Object { "[$_]" }) -join ' ' } else { 'no launch' }
Step 'names arrive exactly as they are: a space at the end stays, capitals are not folded, % & ^ ! survive' ($ended -and $l.Count -eq 1 -and $l[0].Paths.Count -eq $paths.Count -and $missing -eq '') "$($l.Count) launches, $(if ($l.Count) { $l[0].Paths.Count }) paths, missing: $missing"

# 6. three hundred at once: one launch, nothing lost, nothing doubled
$dry = Join-Path $tmp 'big.txt'
$paths = 1..300 | ForEach-Object { "E:\Big selection\clip $_ of 300.mp4" }
$t = [Diagnostics.Stopwatch]::StartNew()
$p = Burst 'squeezer' $paths $dry
$ended = Ended $p 180
$ms = $t.ElapsedMilliseconds
$l = Launches $dry
$got = New-Object System.Collections.Generic.HashSet[string]
$doubled = 0
foreach ($x in $l) { foreach ($q in $x.Paths) { if (-not $got.Add($q)) { $doubled++ } } }
$lost = @($paths | Where-Object { -not $got.Contains($_) }).Count
Step 'three hundred files at once: ONE launch, none lost, none doubled' ($ended -and $l.Count -eq 1 -and $lost -eq 0 -and $doubled -eq 0 -and $got.Count -eq 300) "$($l.Count) launches, $($got.Count) paths, $lost lost, $doubled doubled, $ms ms, all ended: $ended"

# 7. another program holds the pipe's name: it is handed NOTHING, and no path is lost (each file still opens)
$dry = Join-Path $tmp 'held.txt'
$name = 'Underscore.Menu.cutter.' + (Get-Process -Id $PID).SessionId + '.test' + (Mark $dry)
$held = New-Object System.IO.Pipes.NamedPipeServerStream($name, [System.IO.Pipes.PipeDirection]::InOut, 1, [System.IO.Pipes.PipeTransmissionMode]::Byte, [System.IO.Pipes.PipeOptions]::Asynchronous)
$wait = $held.BeginWaitForConnection($null, $null)
$paths = @('C:\v\one.mp4', 'C:\v\two.mp4', 'C:\v\three.mp4')
$p = Burst 'cutter' $paths $dry
$ended = Ended $p 120
$told = 0
if ($wait.IsCompleted) {
    try { $held.EndWaitForConnection($wait); $buf = New-Object byte[] 256; $r = $held.BeginRead($buf, 0, 256, $null, $null); if ($r.AsyncWaitHandle.WaitOne(400)) { $told = $held.EndRead($r) } } catch { }
}
$held.Dispose()
$l = Launches $dry
$got = New-Object System.Collections.Generic.List[string]
foreach ($x in $l) { foreach ($q in $x.Paths) { $got.Add($q) } }
$lost = @($paths | Where-Object { -not $got.Contains($_) }).Count
Step 'another program holding the name is told nothing, and every file is still opened' ($ended -and $told -eq 0 -and $lost -eq 0 -and $got.Count -eq 3) "told $told bytes, $($l.Count) launches, $lost lost, all ended: $ended"

# 7b. a very busy PC starts some copies seconds late: it is still ONE launch (the gatherer waits while copies are around)
$dry = Join-Path $tmp 'late.txt'
$paths = @('C:\w\first.png', 'C:\w\second.png', 'C:\w\slow-2500 third.png', 'C:\w\slow-4600 fourth.png')
$t = [Diagnostics.Stopwatch]::StartNew()
$p = Burst 'morpher' $paths $dry
$ended = Ended $p 60
$ms = $t.ElapsedMilliseconds
$l = Launches $dry
$lost = if ($l.Count -ge 1) { @($paths | Where-Object { -not $l[0].Paths.Contains($_) }).Count } else { 99 }
Step 'copies that start seconds late (a very busy PC) still end in ONE launch with every file' ($ended -and $l.Count -eq 1 -and $lost -eq 0 -and $l[0].Paths.Count -eq 4) "$($l.Count) launches, $lost missing from the first, $ms ms, all ended: $ended"
# ... and one file alone is still opened quickly (no waiting for copies that are not there)
$dry = Join-Path $tmp 'quick.txt'
$t = [Diagnostics.Stopwatch]::StartNew()
$p = Burst 'sizer' @('C:\w\alone') $dry
$ended = Ended $p 30
$ms = $t.ElapsedMilliseconds
$l = Launches $dry
Step 'one file alone is opened without a long wait' ($ended -and $l.Count -eq 1 -and $ms -lt 2500) "$ms ms"

# 7c. the gatherer has gone and others keep arriving: one of them takes over (it must never end with each file alone).
#     Two waves, the second starting while the first is being launched: at most two launches, every path exactly once.
$dry = Join-Path $tmp 'waves.txt'
$first = 1..40 | ForEach-Object { "C:\waves\a $_.txt" }
$second = 1..40 | ForEach-Object { "C:\waves\slow-2600 b $_.txt" }
$p = @(Burst 'renamer' $first $dry) + @(Burst 'renamer' $second $dry)
$ended = Ended $p 120
$l = Launches $dry
$got = New-Object System.Collections.Generic.List[string]
foreach ($x in $l) { foreach ($q in $x.Paths) { $got.Add($q) } }
$lost = @(($first + $second) | Where-Object { -not $got.Contains($_) }).Count
Step 'a second wave that arrives as the first is launched is gathered too: at most two launches, never one per file' ($ended -and $l.Count -ge 1 -and $l.Count -le 2 -and $lost -eq 0 -and $got.Count -eq 80) "$($l.Count) launches, $($got.Count) paths, $lost lost, all ended: $ended"

# 9. two tools at once: a slow selection for one tool never delays a single file for another (hub review 2: 14.8 s)
$dry = Join-Path $tmp 'apart.txt'
$p = Burst 'squeezer' @('C:\s\slow-6000 one.mp4', 'C:\s\slow-6000 two.mp4', 'C:\s\slow-6000 three.mp4') $dry
Start-Sleep -Milliseconds 300
$t = [Diagnostics.Stopwatch]::StartNew()
$q = Burst 'sizer' @('C:\s\alone') $dry
$quick = Ended $q 30
$ms = $t.ElapsedMilliseconds
$ended = (Ended $p 60) -and $quick
$l = Launches $dry
$sz = @($l | Where-Object Tool -eq 'sizer'); $sq = @($l | Where-Object Tool -eq 'squeezer')
Step 'a slow selection for one tool does not hold up a single file for another tool' ($ended -and $ms -lt 2500 -and $sz.Count -eq 1 -and $sq.Count -eq 1 -and $sq[0].Count -eq 3) "sizer took $ms ms, $($l.Count) launches, all ended: $ended"

# 10. the gatherer dies after it took the others' paths and before it opened anything (the others have ended: their
#     paths were taken). Its list is taken over only inside the same burst (a helper within 5 s of its last write);
#     a right-click later than that opens ONLY its own file, and the old paths go to the log.
function DieBurst([string]$dry, [string]$tag, [int]$waitMs) {
    $g = Burst 'renamer' @("C:\d\$tag die-gatherer.txt") $dry
    Start-Sleep -Milliseconds 300
    $others = 1..3 | ForEach-Object { "C:\d\$tag after $_.txt" }
    $p = @($g) + @(Burst 'renamer' $others $dry)
    $ok = Ended $p 60
    Start-Sleep -Milliseconds $waitMs
    $n = Burst 'renamer' @("C:\d\$tag next click.txt") $dry
    $ok = (Ended $n 30) -and $ok
    [pscustomobject]@{ Ok = $ok; Others = $others; Next = "C:\d\$tag next click.txt"; Exit = $g[0].ExitCode }
}
$dry = Join-Path $tmp 'dies.txt'
$r = DieBurst $dry 'same' 0
$l = Launches $dry; $got = AllPaths $l
$lost = @(($r.Others + $r.Next) | Where-Object { -not $got.Contains($_) }).Count
$journals = @(Get-ChildItem -LiteralPath $tmp -Filter '*.taken' -ErrorAction SilentlyContinue).Count
Step 'a gatherer that dies before it opens anything: within the same burst (under 5 s) the next helper of that tool opens what it had taken, none lost' ($r.Ok -and $r.Exit -eq 3 -and $l.Count -eq 1 -and $lost -eq 0 -and $journals -eq 0) "$($l.Count) launches, $lost lost, gatherer exit $($r.Exit), lists left $journals"
$dry = Join-Path $tmp 'dies-later.txt'
$r = DieBurst $dry 'later' 6000
$l = Launches $dry; $got = AllPaths $l
$log = if (Test-Path "$dry.log") { @(Get-Content "$dry.log" -Encoding UTF8) } else { @() }
$logged = @($r.Others | Where-Object { $p0 = $_; @($log | Where-Object { $_ -like "*not opened*$p0" }).Count -eq 1 }).Count
$journals = @(Get-ChildItem -LiteralPath $tmp -Filter '*.taken' -ErrorAction SilentlyContinue).Count
Step 'a right-click 6 s later opens ONLY its own file; the dead gatherer''s paths are in the log, one line each, and its list is gone' ($r.Ok -and $l.Count -eq 1 -and $got.Count -eq 1 -and $got[0] -eq $r.Next -and $logged -eq 3 -and $journals -eq 0) "$($l.Count) launches, $($got.Count) paths, $logged of 3 logged, lists left $journals"

# 11. the tool cannot be started: every path is opened on its own, and what still fails is written in the log
$dry = Join-Path $tmp 'nostart.txt'
$paths = @('C:\f\one.txt', 'C:\f\two.txt', 'C:\f\fail-start three.txt', 'C:\f\four.txt')
$p = Burst 'renamer' $paths $dry
$ended = Ended $p 60
$l = Launches $dry
$got = AllPaths $l
$log = if (Test-Path "$dry.log") { Get-Content "$dry.log" -Encoding UTF8 } else { @() }
$alone = @($l | Where-Object Count -eq 1).Count
Step 'a start that fails: every other path is opened on its own, the one that cannot be is named in the log (nothing dropped without a word)' ($ended -and $l.Count -eq 3 -and $alone -eq 3 -and $got.Count -eq 3 -and -not $got.Contains($paths[2]) -and (($log -join ' ') -match 'fail-start three')) "$($l.Count) launches, log: $($log.Count) lines, all ended: $ended"

# 12. the list file cannot be written: the paths go in groups that fit on a command line, none lost, none doubled
$dry = Join-Path $tmp 'nolist.txt'
$long = 'x' * 120
$paths = @('C:\g\fail-list first.txt') + (1..260 | ForEach-Object { "C:\g\$long $_.txt" })
$p = Burst 'renamer' $paths $dry
$ended = Ended $p 120
$l = Launches $dry
$got = AllPaths $l
$set = New-Object System.Collections.Generic.HashSet[string]; $doubled = 0
foreach ($x in $got) { if (-not $set.Add($x)) { $doubled++ } }
$lost = @($paths | Where-Object { -not $set.Contains($_) }).Count
$log = if (Test-Path "$dry.log") { Get-Content "$dry.log" -Encoding UTF8 } else { @() }
Step 'no list file: the paths are opened in groups that fit on a command line, none lost, none doubled, and the log says so' ($ended -and $l.Count -ge 2 -and $lost -eq 0 -and $doubled -eq 0 -and (($log -join ' ') -match 'could not be written')) "$($l.Count) launches, $lost lost, $doubled doubled, all ended: $ended"

# 13. (with -Thousand) a thousand at once: one launch, nothing lost, nothing doubled
if ($Thousand) {
    $dry = Join-Path $tmp 'thousand.txt'
    $paths = 1..1000 | ForEach-Object { "E:\A thousand\file $_.jpg" }
    $t = [Diagnostics.Stopwatch]::StartNew()
    $p = Flood 'renamer' $paths $dry
    $ended = Ended $p 300
    $ms = $t.ElapsedMilliseconds
    $l = Launches $dry
    $got = AllPaths $l
    $set = New-Object System.Collections.Generic.HashSet[string]; $doubled = 0
    foreach ($x in $got) { if (-not $set.Add($x)) { $doubled++ } }
    $lost = @($paths | Where-Object { -not $set.Contains($_) }).Count
    Step 'a thousand files at once: ONE launch, none lost, none doubled' ($ended -and $l.Count -eq 1 -and $lost -eq 0 -and $doubled -eq 0) "$($l.Count) launches, $($set.Count) paths, $lost lost, $doubled doubled, $ms ms, all ended: $ended"
}

# 8. nonsense in, nothing out
$dry = Join-Path $tmp 'bad.txt'
$env:UNDERSCORE_MENU_DRY = $dry
$a = Start-Process -FilePath $exe -ArgumentList @('renamer') -PassThru -Wait -WindowStyle Hidden
$b = Start-Process -FilePath $exe -PassThru -Wait -WindowStyle Hidden
$c = Start-Process -FilePath $exe -ArgumentList @('evil', '"C:\x\a.txt"') -PassThru -Wait -WindowStyle Hidden
$d = Start-Process -FilePath $exe -ArgumentList @('--tool', '"C:\x\a.txt"') -PassThru -Wait -WindowStyle Hidden
$env:UNDERSCORE_MENU_DRY = $null
Step 'called without a file, or for something that is not a tool: it does nothing' ($a.ExitCode -eq 2 -and $b.ExitCode -eq 2 -and $c.ExitCode -eq 2 -and $d.ExitCode -eq 2 -and -not (Test-Path $dry)) "$($a.ExitCode) $($b.ExitCode) $($c.ExitCode) $($d.ExitCode)"

$left = @($script:mine | Where-Object { -not $_.HasExited }).Count
foreach ($x in @($script:mine | Where-Object { -not $_.HasExited })) { try { $x.Kill() } catch { } }
Step 'no helper of this test left running (only its own are counted)' ($left -eq 0) "$left of $($script:mine.Count)"
Remove-Item -LiteralPath $tmp -Recurse -Force -Confirm:$false -ErrorAction SilentlyContinue
if ($fail -eq 0) { 'MENU TEST PASS' } else { "MENU TEST FAIL ($fail)"; exit 1 }
