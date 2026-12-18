# Drives a running Valorant Porting window through UI Automation (no mouse or keyboard) and
# captures it with PrintWindow, including bursts of frames for motion review.
#
#   vp-ui.ps1 shot  <out.png>
#   vp-ui.ps1 nav   <AutomationId>                         invoke a button (e.g. NavFiles)
#   vp-ui.ps1 tab   <Name>                                 select a TabItem by header name
#   vp-ui.ps1 tabindex <i>                                 select the i-th on-screen TabItem
#   vp-ui.ps1 item  <ListAutomationId> <index>             select an item in a list
#   vp-ui.ps1 burst <outDir> <frames> <action> <args...>   run an action, then capture frames back to back
#   vp-ui.ps1 size  <width> <height>                       resize the window (physical pixels)
param([Parameter(Position = 0)][string]$Command, [Parameter(Position = 1, ValueFromRemainingArguments)][string[]]$Rest)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, UIAutomationClient, UIAutomationTypes
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class VpWin {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int cy, uint f);
  public struct R { public int L, T, Ri, B; }
}
"@
[VpWin]::SetProcessDPIAware() | Out-Null

$process = Get-Process ValorantPorting -ErrorAction Stop | Where-Object MainWindowHandle -ne 0 | Select-Object -First 1
$handle = $process.MainWindowHandle
$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
$tree = [System.Windows.Automation.TreeScope]::Descendants

function Find([System.Windows.Automation.Condition]$condition) {
    $found = $root.FindFirst($tree, $condition)
    if (-not $found) { throw "Element not found: $condition" }
    $found
}
function ById($id) { Find (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)) }

function Grab {
    $r = New-Object VpWin+R; [VpWin]::GetWindowRect($handle, [ref]$r) | Out-Null
    $bmp = New-Object System.Drawing.Bitmap ($r.Ri - $r.L), ($r.B - $r.T)
    $g = [System.Drawing.Graphics]::FromImage($bmp); $dc = $g.GetHdc()
    [VpWin]::PrintWindow($handle, $dc, 2) | Out-Null
    $g.ReleaseHdc($dc); $g.Dispose()
    $bmp
}

function Act([string]$name, [string[]]$a) {
    switch ($name) {
        'nav' { (ById $a[0]).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
        'tab' {
            $c = New-Object System.Windows.Automation.AndCondition(
                (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::TabItem)),
                (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $a[0])))
            (Find $c).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        }
        'item' {
            $list = ById $a[0]
            $items = $list.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
            $items[[int]$a[1]].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        }
        'tabindex' {
            $c = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::TabItem)
            $tabs = $root.FindAll($tree, $c) | Where-Object { -not $_.Current.IsOffscreen }
            @($tabs)[[int]$a[0]].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        }
        'none' { }
        default { throw "Unknown action $name" }
    }
}

switch ($Command) {
    'shot' { $b = Grab; $b.Save($Rest[0]); $b.Dispose() }
    'size' { [VpWin]::SetWindowPos($handle, [IntPtr]::Zero, 0, 0, [int]$Rest[0], [int]$Rest[1], 0x0016) | Out-Null }
    'burst' {
        $dir = $Rest[0]; $count = [int]$Rest[1]
        New-Item -ItemType Directory -Force $dir | Out-Null
        Remove-Item "$dir\*.png" -ErrorAction SilentlyContinue
        $frames = New-Object System.Collections.Generic.List[object]
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $frames.Add(@((Grab), 0))
        $clock.Restart()
        Act $Rest[2] ($Rest | Select-Object -Skip 3)
        for ($i = 0; $i -lt $count; $i++) { $frames.Add(@((Grab), $clock.Elapsed.TotalMilliseconds)) }
        $i = 0
        foreach ($f in $frames) {
            $f[0].Save(("{0}\f{1:D2}_{2:0000}ms.png" -f $dir, $i, $f[1])); $f[0].Dispose(); $i++
        }
        "captured $($frames.Count) frames in $([int]$clock.Elapsed.TotalMilliseconds) ms"
    }
    default { Act $Command $Rest }
}
