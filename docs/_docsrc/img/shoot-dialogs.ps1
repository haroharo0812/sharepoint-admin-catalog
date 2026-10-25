<#
  機能説明書用: docs\screenshots (アプリの --shots --demo で撮ったもの) に無い画面を撮る。
  通常の DB ((localdb)\SpoCatalog の SpoCatalog) で起動し、ダイアログは開いて撮ったらウィンドウを閉じる (やめる と同じ)。何も保存しない。
  powershell -ExecutionPolicy Bypass -File shoot-dialogs.ps1
#>
$ErrorActionPreference = 'Stop'
$Exe = 'C:\Users\HideoA\Desktop\Calude\sharepoint-admin-catalog\dist\SpoCatalog.exe'
$Out = $PSScriptRoot
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class Wins {
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  public static List<long> Of(int pid) {
    var r = new List<long>();
    EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) r.Add(h.ToInt64()); return true; }, IntPtr.Zero);
    return r;
  }
}
'@
Add-Type -Namespace Shot -Name Native -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool PrintWindow(System.IntPtr h, System.IntPtr hdc, uint f);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool GetWindowRect(System.IntPtr h, out RECT r);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool MoveWindow(System.IntPtr h, int x, int y, int w, int hh, bool r);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool PostMessage(System.IntPtr h, uint m, System.IntPtr w, System.IntPtr l);
public struct RECT { public int Left, Top, Right, Bottom; }
'@
$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]

function Save([IntPtr]$h, [string]$name) {
    $r = New-Object Shot.Native+RECT
    [Shot.Native]::GetWindowRect($h, [ref]$r) | Out-Null
    $w = $r.Right - $r.Left; $hh = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap($w, $hh)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc(); [Shot.Native]::PrintWindow($h, $hdc, 2) | Out-Null; $g.ReleaseHdc($hdc); $g.Dispose()
    $p = Join-Path $Out "$name.png"; $bmp.Save($p, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    Write-Host "saved: $p ($w x $hh)"
}
function Find($root, $type, $name) {
    $c1 = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $type)
    $c2 = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
    return $root.FindFirst($TS::Descendants, (New-Object System.Windows.Automation.AndCondition($c1, $c2)))
}
function SelectTab($root, $name) {
    $t = Find $root $CT::TabItem $name
    if (-not $t) { throw "tab not found: $name" }
    $t.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 1500
}
function Press($root, $name) {
    $b = Find $root $CT::Button $name
    if (-not $b) { throw "button not found: $name" }
    # モーダルを開くボタンは UIA の Invoke が戻らないので BM_CLICK を非同期で送る
    [Shot.Native]::PostMessage([IntPtr]$b.Current.NativeWindowHandle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
}
function SelectFirstItem($root, $listIndex) {
    $c = New-Object System.Windows.Automation.OrCondition(
        (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::List)),
        (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::DataGrid)),
        (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Table)))
    $lists = $root.FindAll($TS::Descendants, $c)
    $vis = @(); foreach ($l in $lists) { $r = $l.Current.BoundingRectangle; if ($r.Width -gt 0 -and $r.Height -gt 0 -and -not $l.Current.IsOffscreen) { $vis += $l } }
    $vis = @($vis | Sort-Object { $_.Current.BoundingRectangle.Left }, { $_.Current.BoundingRectangle.Top })
    Write-Host "lists: $($vis.Count) $(($vis | ForEach-Object { $_.Current.ControlType.ProgrammaticName }) -join ',')"
    $l = $vis[$listIndex]
    foreach ($it in $l.FindAll($TS::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
        try { $it.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 800; return } catch {}
    }
    Write-Host 'no selectable item'
}
function Handles($procId) { return @([Wins]::Of($procId)) }
function Dialog($procId, $before, $name) {
    for ($t = 0; $t -lt 20; $t++) {
        Start-Sleep -Milliseconds 500
        foreach ($w in [Wins]::Of($procId)) {
            if ($before -notcontains $w) {
                Start-Sleep -Milliseconds 1200
                Save ([IntPtr]$w) $name
                [Shot.Native]::PostMessage([IntPtr]$w, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null; Start-Sleep -Milliseconds 1000
                return
            }
        }
    }
    Write-Host "no dialog: $name"
}

$proc = Start-Process -FilePath $Exe -PassThru
try {
    $splashSaved = $false; $main = $null
    $deadline = [DateTime]::Now.AddSeconds(600)
    while (-not $main -and [DateTime]::Now -lt $deadline) {
        Start-Sleep -Milliseconds 150
        $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $proc.Id)
        try { $wins = $AE::RootElement.FindAll($TS::Children, $cond) } catch { continue }
        foreach ($w in $wins) {
            try { $r = $w.Current.BoundingRectangle } catch { continue }
            if ($r.Width -gt 0 -and $r.Width -lt 700 -and -not $splashSaved) { Start-Sleep -Milliseconds 300; try { Save ([IntPtr]$w.Current.NativeWindowHandle) '_splash_tmp' } catch {}; $splashSaved = $true }
            elseif ($r.Width -ge 1000) { $main = $w }
        }
    }
    if (-not $main) { throw 'main window not found' }
    $h = [IntPtr]$main.Current.NativeWindowHandle
    [Shot.Native]::MoveWindow($h, 20, 20, 1600, 960, $true) | Out-Null
    Start-Sleep -Milliseconds 3000
    [Shot.Native]::SetForegroundWindow($h) | Out-Null




    SelectTab $main '更新履歴'
    SelectTab $main 'MS Learn からの取得の記録'
    SelectFirstItem $main 0
    Save $h 'S07_更新履歴_取得の記録'
    $b = Handles $proc.Id; Press $main '取得ログを見る…'; Dialog $proc.Id $b 'S08_取得ログ'
    SelectTab $main '定義の版'

    SelectTab $main '取得元と設定'
    $b = Handles $proc.Id; Press $main '追加…'; Dialog $proc.Id $b 'S09_取得元を追加'
    SelectFirstItem $main 0
    $b = Handles $proc.Id; Press $main '編集…'; Dialog $proc.Id $b 'S10_取得元を編集'
    SelectTab $main 'ホーム'
}
finally {
    Start-Sleep -Milliseconds 500
    if (-not $proc.HasExited) { $proc.CloseMainWindow() | Out-Null; Start-Sleep -Milliseconds 1500 }
    if (-not $proc.HasExited) { $proc.Kill() }
}
