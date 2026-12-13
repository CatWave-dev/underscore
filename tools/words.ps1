# Reads the SOURCES of one project and checks its words (see docs\FRENCH.md):
#   - every fixed text the code or a layout shows has words in every language table of that project
#   - no table holds words that nothing asks for, and no text has two different words
#   - a layout holds no text the language part cannot reach
# It runs nothing and opens nothing.
#   -Tool hub|hauler|sizer|morpher|squeezer|cutter|renamer|finder|caster     (hub = everything the app is built from)
#   -List     also print every text that is asked for
#   -Dir      another project folder (for a test of this script itself)
# Last line: WORDS PASS (...) or WORDS FAIL (...). Exit code 0 or 1.
param([string]$Tool = 'hub', [switch]$List, [string]$Dir)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dir = if ($Dir) { $Dir } elseif ($Tool -eq 'hub') { Join-Path $root 'src' } else { Join-Path $root "$Tool\src" }
$proj = @(Get-ChildItem -LiteralPath $dir -Filter *.csproj -File)
if ($proj.Count -ne 1) { "WORDS FAIL (no project in $dir)"; exit 1 }

# Texts are told apart to the letter ("Copy" is not "copy"), and a text may be the word "keys" or "count":
# so these are real dictionaries, and never read with .Keys or .Count (PowerShell would look the WORD up).
function NewMap { New-Object 'System.Collections.Generic.Dictionary[string,string]' ([StringComparer]::Ordinal) }
function NewSet { New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal) }

# ---- which files the project is built from -------------------------------------------------------------------
$files = New-Object System.Collections.Generic.List[string]
foreach ($f in Get-ChildItem -LiteralPath $dir -File | Where-Object { $_.Extension -in '.cs', '.xaml' }) { $files.Add($f.FullName) }
[xml]$px = [IO.File]::ReadAllText($proj[0].FullName)
foreach ($item in $px.SelectNodes('//*[@Include]')) {
    # a path may hold a * in its last part (..\hauler\src\*.cs): the folder is resolved, the last part is a pattern
    $excluded = @()
    if ($item.Exclude) {
        foreach ($e in $item.Exclude.Split(';')) {
            $e = $e.Trim()
            if ($e) { $excluded += (Join-Path ([IO.Path]::GetFullPath((Join-Path $dir (Split-Path -Parent $e)))) (Split-Path -Leaf $e)) }
        }
    }
    foreach ($inc in $item.Include.Split(';')) {
        $inc = $inc.Trim()
        if (-not $inc -or $inc -notmatch '\.(cs|xaml)$' -or $inc.Contains('$(') -or $inc.Contains('**')) { continue }
        $folder = [IO.Path]::GetFullPath((Join-Path $dir (Split-Path -Parent $inc)))
        if (-not (Test-Path -LiteralPath $folder)) { continue }
        foreach ($f in Get-ChildItem -LiteralPath $folder -Filter (Split-Path -Leaf $inc) -File) {
            $out = $false
            foreach ($e in $excluded) { if ($f.FullName -like $e) { $out = $true } }
            if ($out) { continue }
            if (-not $files.Contains($f.FullName)) { $files.Add($f.FullName) }
        }
    }
}
# not the language part itself, and not the hub's copies of the tools' layouts (gen\ is made from the tools' own files)
$files = @($files | Where-Object { (Split-Path -Leaf $_) -ne 'Lang.cs' -and $_ -notmatch '\\(gen|obj|bin)\\' })

$problems = New-Object System.Collections.Generic.List[string]
$strRx = '"(?:[^"\\]|\\.)*"'

function Unescape([string]$lit) {
    # a plain C# text "..." -> what it holds
    $s = $lit.Substring(1, $lit.Length - 2)
    [regex]::Replace($s, '\\(u[0-9A-Fa-f]{4}|x[0-9A-Fa-f]{1,4}|.)', {
        param($m)
        $e = $m.Groups[1].Value
        switch -CaseSensitive ($e[0]) {
            'n' { "`n" } 'r' { "`r" } 't' { "`t" } '0' { [string][char]0 }
            'u' { [string][char][Convert]::ToInt32($e.Substring(1), 16) }
            'x' { [string][char][Convert]::ToInt32($e.Substring(1), 16) }
            default { $e }
        }
    })
}
function Short([string]$p) { if ($p.StartsWith($root)) { $p.Substring($root.Length + 1) } else { Split-Path -Leaf $p } }
function HasLetter([string]$s) { $s -match '\p{L}' }
function Show([string]$s) { '"' + $s.Replace("`n", '\n').Replace([string][char]0xA0, '·') + '"' }

# ---- the tables ------------------------------------------------------------------------------------------------
$codes = New-Object System.Collections.Generic.List[string]
$tables = @{}          # language code -> map (english -> words)
$tableOf = @{}         # language code -> map (english -> file)
$own = @{}             # language code -> the English texts of tables that live in this project's own folder
$tableFiles = @()
foreach ($f in $files | Where-Object { $_ -match '\.cs$' }) {
    $text = [IO.File]::ReadAllText($f)
    $m = [regex]::Match($text, 'Lang\.Add\(\s*"([a-z]{2})"\s*,\s*Words\s*\)')
    if (-not $m.Success) { continue }
    $tableFiles += $f
    $code = $m.Groups[1].Value
    if (-not $codes.Contains($code)) { $codes.Add($code); $tables[$code] = NewMap; $tableOf[$code] = NewMap; $own[$code] = NewSet }
    $start = [regex]::Match($text, 'Words\s*=\s*(new\s*(string)?\s*\[\s*\]\s*)?\{')
    if (-not $start.Success) { $problems.Add("$(Short $f): no 'Words = { ... }' found"); continue }
    $lits = New-Object System.Collections.Generic.List[string]
    $ended = $false
    foreach ($line in $text.Substring($start.Index + $start.Length).Split("`n")) {
        if ($line.Trim().StartsWith('}')) { $ended = $true; break }
        foreach ($tok in [regex]::Matches($line, "$strRx|//.*`$|[@`$]+`"|\+")) {
            $v = $tok.Value
            if ($v.StartsWith('//')) { break }
            if ($v[0] -ne '"') { $problems.Add("$(Short $f): a table holds plain texts only, one per item (no +, no @ or `$ texts): $($line.Trim())"); break }
            $lits.Add((Unescape $v))
        }
    }
    if (-not $ended) { $problems.Add("$(Short $f): the table has no end") }
    if ($lits.Count % 2 -ne 0) { $problems.Add("$(Short $f): an odd number of texts in the table (each English needs its words)") }
    $isOwn = ((Split-Path -Parent $f) -eq $dir) -or ($Tool -eq 'hub')
    for ($i = 0; $i + 1 -lt $lits.Count; $i += 2) {
        $en = $lits[$i]; $w = $lits[$i + 1]
        if ($tables[$code].ContainsKey($en)) {
            $old = $tables[$code].get_Item($en); $oldFile = $tableOf[$code].get_Item($en)
            if ($old -cne $w) { $problems.Add("$code clash: $(Show $en) is $(Show $old) in $(Short $oldFile) and $(Show $w) in $(Short $f)") }
            elseif ($oldFile -eq $f) { $problems.Add("$(Short $f): $(Show $en) is there twice") }
            continue
        }
        $tables[$code].Add($en, $w); $tableOf[$code].Add($en, $f)
        if ($isOwn) { [void]$own[$code].Add($en) }
    }
}

# ---- the texts the code asks for ---------------------------------------------------------------------------------
$asked = NewMap        # english (or english##meaning) -> the first place that asks for it
$dynamic = 0
function Ask([string]$key, [string]$where) {
    if ((HasLetter $key) -and -not $asked.ContainsKey($key)) { $asked.Add($key, $where) }
}

foreach ($f in $files | Where-Object { $_ -match '\.cs$' -and $tableFiles -notcontains $_ }) {
    $text = [IO.File]::ReadAllText($f)
    $name = Short $f
    foreach ($m in [regex]::Matches($text, "Lang\.(T|F|K)\(\s*($strRx)(\s*,\s*($strRx)\s*\))?")) {
        $key = Unescape $m.Groups[2].Value
        if ($m.Groups[1].Value -eq 'T' -and $m.Groups[4].Success) { $key = $key + '##' + (Unescape $m.Groups[4].Value) }
        Ask -key $key -where $name
    }
    foreach ($m in [regex]::Matches($text, "Lang\.N\((?:[^`"();]|\((?:[^()`"]|\([^()`"]*\))*\))*?,\s*($strRx)\s*,\s*($strRx)")) {
        $one = Unescape $m.Groups[1].Value; $many = Unescape $m.Groups[2].Value
        if ($one -ceq $many) { Ask -key ($one + '##one') -where $name; Ask -key ($one + '##many') -where $name }
        else { Ask -key $one -where $name; Ask -key $many -where $name }
    }
    foreach ($m in [regex]::Matches($text, 'Lang\.(T|F|K|N)\(\s*(\$@?"|@\$?"|""")')) {
        $problems.Add("${name}: a text for Lang.$($m.Groups[1].Value) must be a plain ""..."" (no `$"", no @"", no """""")")
    }
    $dynamic += [regex]::Matches($text, 'Lang\.(T|F)\(\s*[A-Za-z_(]').Count
}

# ---- the layouts -------------------------------------------------------------------------------------------------
$textAttributes = 'Text', 'Content', 'ToolTip', 'Header', 'Title', 'ToolTipService.ToolTip'
$textHosts = 'TextBlock', 'Run', 'Span', 'Bold', 'Italic', 'Underline', 'Hyperlink', 'Button', 'ToggleButton', 'RepeatButton', 'Label', 'CheckBox',
             'RadioButton', 'MenuItem', 'ToolTip', 'ComboBoxItem', 'ListBoxItem', 'GroupBox', 'Expander', 'TabItem', 'ContentControl', 'Window'
foreach ($f in $files | Where-Object { $_ -match '\.xaml$' }) {
    $name = Short $f
    try { [xml]$x = [IO.File]::ReadAllText($f) } catch { $problems.Add("${name}: cannot be read as a layout ($($_.Exception.Message))"); continue }
    foreach ($el in $x.SelectNodes('//*')) {
        $local = $el.LocalName
        $hidden = $false
        for ($a = $el; $a -and $a.NodeType -eq 'Element'; $a = $a.ParentNode) {
            if ($a.LocalName -match 'Template$' -or $a.LocalName -eq 'Style' -or $a.LocalName -match '\.Resources$') { $hidden = $true; break }
        }
        foreach ($at in $el.Attributes) {
            $v = [string]$at.Value
            # {w:T 'words'} anywhere
            foreach ($m in [regex]::Matches($v, "\{w:T\s+'((?:[^'\\]|\\.)*)'\s*\}")) { Ask -key ([regex]::Replace($m.Groups[1].Value, '\\(.)', '$1')) -where $name }
            foreach ($m in [regex]::Matches($v, "\{w:T\s+(?:English=)?([^'}\s][^}]*)\}")) { Ask -key ($m.Groups[1].Value.Trim()) -where $name }
            if ($v.StartsWith('{}')) { $v = $v.Substring(2) } elseif ($v.StartsWith('{')) { continue }
            if (-not (HasLetter $v)) { continue }
            if ($local -eq 'Setter') {
                if ($at.LocalName -eq 'Value' -and ($textAttributes -contains $el.GetAttribute('Property'))) { $problems.Add("${name}: a text in a style ($(Show $v)): write Value=""{w:T '...'}""") }
                continue
            }
            if ($textAttributes -notcontains $at.LocalName -or $at.Prefix) { continue }
            if ($local -in 'TextBox', 'PasswordBox', 'RichTextBox') { continue }
            if ($hidden) { $problems.Add("${name}: $(Show $v) sits inside a template, a style or resources, where Lang.Apply does not reach: write {w:T '...'}"); continue }
            Ask -key $v -where $name
        }
        foreach ($t in $el.ChildNodes) {
            if ($t.NodeType -in 'Text', 'CDATA' -and (HasLetter $t.Value) -and $textHosts -contains $local) {
                $problems.Add("${name}: text written between tags ($(Show $t.Value.Trim())) in <$local>: put it in Text=""..."" or Content=""..."" (a run: <Run Text=""...""/>)")
            }
        }
    }
}

# ---- compare -----------------------------------------------------------------------------------------------------
$askedKeys = @($asked.get_Keys() | Sort-Object)
$askedPlain = NewSet
foreach ($key in $askedKeys) { $cut = $key.IndexOf('##'); if ($cut -ge 0) { [void]$askedPlain.Add($key.Substring(0, $cut)) } }
foreach ($code in $codes) {
    foreach ($key in $askedKeys) {
        $plain = $key
        $cut = $key.IndexOf('##'); if ($cut -ge 0) { $plain = $key.Substring(0, $cut) }
        if (-not $tables[$code].ContainsKey($key) -and -not $tables[$code].ContainsKey($plain)) { $problems.Add("$code missing: $(Show $key)   ($($asked.get_Item($key)))") }
    }
    foreach ($en in (@($own[$code]) | Sort-Object)) {
        # a plain text also serves every asked "text##meaning" that has no line of its own
        if (-not $asked.ContainsKey($en) -and -not $askedPlain.Contains($en)) { $problems.Add("$code not used: $(Show $en)   ($(Short $tableOf[$code].get_Item($en)))") }
    }
}
if ($codes.Count -eq 0 -and $askedKeys.Count -gt 0) { $problems.Add("no language table in this project, and $($askedKeys.Count) texts ask for words") }

if ($List) { $askedKeys | ForEach-Object { "  $(Show $_)" } }
$problems | ForEach-Object { $_ }
$sum = "$Tool`: $($askedKeys.Count) texts asked for, " + (($codes | Sort-Object | ForEach-Object { "$_ $($tables[$_].get_Count()) pairs" }) -join ', ') + ", $dynamic asked by a name"
if ($problems.Count -eq 0) { "WORDS PASS ($sum)"; exit 0 }
"WORDS FAIL ($($problems.Count) problems; $sum)"
exit 1
