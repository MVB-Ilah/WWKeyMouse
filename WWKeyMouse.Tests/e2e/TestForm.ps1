# Cửa sổ đích cho Run-E2E.ps1 (chạy trong process riêng để script chính không bị ShowDialog chặn).
#   -Mode text       : ô chữ nhiều dòng toàn "alpha" - double-click/kéo ở đâu cũng trúng chữ
#   -Mode fullscreen : cửa sổ không viền phủ kín màn hình (giả game toàn màn hình)
param([string]$Mode = 'text', [string]$Title = 'wwkm-e2e')
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$f = New-Object System.Windows.Forms.Form
$f.Text = $Title
if ($Mode -eq 'fullscreen') {
    $f.FormBorderStyle = 'None'
    $f.WindowState = 'Maximized'
    $f.TopMost = $true
    $f.BackColor = 'Black'
} else {
    $f.Width = 1000; $f.Height = 650
    $f.StartPosition = 'CenterScreen'
    $tb = New-Object System.Windows.Forms.TextBox
    $tb.Multiline = $true
    $tb.ScrollBars = 'Vertical'
    $tb.Dock = 'Fill'
    $tb.HideSelection = $false
    $tb.Font = New-Object System.Drawing.Font('Consolas', 14)
    $tb.Text = ((1..30 | ForEach-Object { (1..12 | ForEach-Object { 'alpha' }) -join ' ' }) -join "`r`n")
    $f.Controls.Add($tb)
    $f.Add_Shown({ $tb.Select(0, 0); $f.Activate() })
}
[void]$f.ShowDialog()
