# Runs ON the invisible desktop (started through ondesk.exe): opens one real tool window, reads it with UI Automation,
# presses one button, and writes what it saw to a file. Proof that a real window lives and answers there.
param([string]$Exe, [string]$Folder, [string]$Out)
$ErrorActionPreference = 'Stop'
try {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $p = Start-Process -FilePath $Exe -ArgumentList "`"$Folder`"" -PassThru
    $win = $null
    for ($i = 0; $i -lt 100 -and -not $win; $i++) {
        Start-Sleep -Milliseconds 200
        $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
        $win = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
    }
    if (-not $win) { "NO WINDOW FOUND for pid $($p.Id)" | Out-File -LiteralPath $Out -Encoding utf8; try { $p.Kill() } catch { }; exit 3 }
    Start-Sleep -Milliseconds 1500
    $all = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $named = @($all | Where-Object { $_.Current.AutomationId }).Count
    $texts = @($all | Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Text } | ForEach-Object { $_.Current.Name } | Where-Object { $_ }) | Select-Object -First 400
    $r = $win.Current.BoundingRectangle
    @("window: $($win.Current.Name)   at $([int]$r.X),$([int]$r.Y)  size $([int]$r.Width) x $([int]$r.Height)",
      "controls seen: $($all.Count), with an id: $named",
      "texts that mention the test files: $(@($texts | Where-Object { $_ -like '*IMG_*' }).Count)",
      "a few texts: $(($texts | Select-Object -First 12) -join ' | ')") | Out-File -LiteralPath $Out -Encoding utf8
    $p.CloseMainWindow() | Out-Null
    if (-not $p.WaitForExit(5000)) { try { $p.Kill() } catch { } }
    exit 0
}
catch { "ERROR: $($_.Exception.Message)" | Out-File -LiteralPath $Out -Encoding utf8; exit 1 }
