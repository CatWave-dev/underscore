# Speed test: the same folder copied by Explorer's own copy engine, by robocopy, and by Hauler.
# Everything happens in <project>\bench-tmp (and -Dest if given). Both are wiped at the end.
#   -Scenario small | big | both | mixed (mixed = how good the time estimate is)      -Dest "X:\some\hauler-bench"   (another drive; default = same drive)
param([string]$Scenario = 'both', [int]$Small = 20000, [int]$BigCount = 3, [int]$BigMB = 2000, [string]$Dest = '', [int]$Rounds = 2)

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'app\Hauler.exe'
$work = Join-Path $root 'bench-tmp'
if (-not $Dest) { $Dest = Join-Path $work 'dst' }
if ($Dest -notmatch 'hauler') { 'the destination path must contain "hauler" (it gets wiped)'; exit 1 }

function Wipe([string]$dir) {
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force -Confirm:$false }
}

function Count([string]$dir) {
    if (-not (Test-Path -LiteralPath $dir)) { return 0 }
    @([IO.Directory]::EnumerateFiles($dir, '*', [IO.SearchOption]::AllDirectories)).Count
}

function Make-Small([string]$dir, [int]$count) {
    $rnd = New-Object Random 7
    $buf = New-Object byte[] 40000
    $rnd.NextBytes($buf)
    for ($i = 0; $i -lt $count; $i++) {
        $d = Join-Path $dir ('d{0:000}' -f ($i % 200))
        if ($i -lt 200) { [IO.Directory]::CreateDirectory($d) | Out-Null }
        $len = 1500 + (($i * 7919) % 30000)
        $fs = [IO.File]::Create((Join-Path $d "f$i.dat"))
        $fs.Write($buf, 0, $len)
        $fs.Close()
    }
}

function Make-Big([string]$dir, [int]$count, [int]$mb) {
    [IO.Directory]::CreateDirectory($dir) | Out-Null
    $rnd = New-Object Random 9
    $buf = New-Object byte[] (16MB)
    $rnd.NextBytes($buf)
    for ($i = 0; $i -lt $count; $i++) {
        $fs = [IO.File]::Create((Join-Path $dir "big$i.bin"))
        for ($w = 0; $w -lt $mb; $w += 16) { $fs.Write($buf, 0, $buf.Length) }
        $fs.Close()
    }
}

# Explorer's engine (the same one a drag and drop uses), without its window
function Copy-Explorer([string]$from, [string]$to, [int]$expected) {
    [IO.Directory]::CreateDirectory($to) | Out-Null
    $shell = New-Object -ComObject Shell.Application
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $shell.NameSpace($to).CopyHere($from, 0x614)
    $target = Join-Path $to (Split-Path $from -Leaf)
    while ((Count $target) -lt $expected -and $sw.Elapsed.TotalSeconds -lt 900) { Start-Sleep -Milliseconds 100 }
    $sw.Elapsed.TotalSeconds
}

function Copy-Robocopy([string]$from, [string]$to, [string]$extra) {
    $target = Join-Path $to (Split-Path $from -Leaf)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    if ($extra) { & robocopy.exe $from $target /E /NFL /NDL /NP /NJH /NJS /R:0 /W:0 $extra | Out-Null }
    else { & robocopy.exe $from $target /E /NFL /NDL /NP /NJH /NJS /R:0 /W:0 | Out-Null }
    $sw.Elapsed.TotalSeconds
}

function Copy-Hauler([string]$from, [string]$to, [int]$threads = 0) {
    $out = Join-Path $work 'hauler-run.txt'
    Remove-Item $out -ErrorAction SilentlyContinue
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $exe -ArgumentList @('--run', 'copy', "`"$from`"", "`"$to`"", "`"$out`"", $threads) -Wait -PassThru
    $wall = $sw.Elapsed.TotalSeconds
    $script:lastHauler = if (Test-Path $out) { (Get-Content $out -Encoding UTF8) -join ' | ' } else { "no result, exit $($p.ExitCode)" }
    $wall
}

function Bench([string]$name, [string]$src) {
    $files = Count $src
    $bytes = 0
    foreach ($f in [IO.Directory]::EnumerateFiles($src, '*', [IO.SearchOption]::AllDirectories)) { $bytes += (New-Object IO.FileInfo $f).Length }
    ''
    "== $name : $files files, $([math]::Round($bytes / 1GB, 2)) GB   ($src -> $Dest)"
    $best = @{}
    foreach ($round in 1..$Rounds) {
        foreach ($who in 'explorer', 'robocopy', 'robocopy /MT:8', 'hauler') {
            Wipe $Dest
            [IO.Directory]::CreateDirectory($Dest) | Out-Null
            $t = switch ($who) {
                'explorer' { Copy-Explorer $src $Dest $files }
                'robocopy' { Copy-Robocopy $src $Dest '' }
                'robocopy /MT:8' { Copy-Robocopy $src $Dest '/MT:8' }
                'hauler' { Copy-Hauler $src $Dest }
            }
            $got = Count (Join-Path $Dest (Split-Path $src -Leaf))
            if ($got -ne $files) { "   $who : INCOMPLETE ($got of $files files)"; continue }
            if (-not $best.ContainsKey($who) -or $t -lt $best[$who]) { $best[$who] = $t }
        }
    }
    foreach ($who in 'explorer', 'robocopy', 'robocopy /MT:8', 'hauler') {
        if (-not $best.ContainsKey($who)) { continue }
        $t = $best[$who]
        $x = if ($best.ContainsKey('explorer') -and $t -gt 0) { [math]::Round($best['explorer'] / $t, 1) } else { 0 }
        '   {0,-15} {1,7:n2} s   {2,7:n0} MB/s   {3,7:n0} files/s   x{4} vs Explorer' -f $who, $t, ($bytes / 1MB / $t), ($files / $t), $x
    }
    "   hauler detail: $script:lastHauler"
}

function Bench-Mixed([string]$src) {
    ''
    "== mixed job, Hauler only: $(Count $src) files   ($src -> $Dest)"
    foreach ($th in 0, 16, 0) {
        Wipe $Dest
        [IO.Directory]::CreateDirectory($Dest) | Out-Null
        $t = Copy-Hauler $src $Dest $th
        '   threads {0,-4} {1,7:n2} s   {2}' -f $(if ($th) { $th } else { 'auto' }), $t, $script:lastHauler
    }
}

Wipe $work
[IO.Directory]::CreateDirectory($work) | Out-Null
"making test data..."
if ($Scenario -in 'small', 'both') { Make-Small (Join-Path $work 'small') $Small }
if ($Scenario -in 'big', 'both') { Make-Big (Join-Path $work 'big') $BigCount $BigMB }
if ($Scenario -in 'small', 'both') { Bench 'many small files' (Join-Path $work 'small') }
if ($Scenario -in 'big', 'both') { Bench 'a few big files' (Join-Path $work 'big') }
if ($Scenario -eq 'mixed') {
    Make-Small (Join-Path $work 'mixed\small') 40000
    Make-Big (Join-Path $work 'mixed\medium') 150 32
    Make-Big (Join-Path $work 'mixed\large') 4 2000
    Bench-Mixed (Join-Path $work 'mixed')
}
Wipe $Dest
Wipe $work
''
'BENCH DONE'
exit 0
