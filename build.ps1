# Builds Uproot.exe with the C# compiler included in Windows. Add -Tests to build the test runner too, -Package to make the release zip.
param([switch]$Tests, [switch]$Package)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fx = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$ico = "$root\src\app.ico"

if (-not (Test-Path $ico)) {
  Add-Type -AssemblyName System.Drawing
  $b = New-Object Drawing.Bitmap 256, 256
  $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'
  $p = New-Object Drawing.Drawing2D.GraphicsPath
  foreach ($a in @(8,8,180), @(168,8,270), @(168,168,0), @(8,168,90)) { $p.AddArc($a[0], $a[1], 80, 80, $a[2], 90) }
  $p.CloseFigure(); $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(31,107,79))), $p)
  $pen = New-Object Drawing.Pen ([Drawing.Color]::White), 20; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
  $g.DrawLine($pen, 128, 176, 128, 58); $g.DrawLines($pen, [Drawing.Point[]]@('84,100','128,56','172,100'))
  $g.DrawLine($pen, 128, 160, 76, 204); $g.DrawLine($pen, 128, 160, 180, 204)
  $m = New-Object IO.MemoryStream; $b.Save($m, 'Png'); $png = $m.ToArray()
  $w = New-Object IO.BinaryWriter ([IO.File]::Create($ico))
  $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]1); $w.Write([byte[]](0,0,0,0)); $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$png.Length); $w.Write([uint32]22); $w.Write($png); $w.Close()
}

$common = '/nologo', '/optimize+', '/platform:x64', '/codepage:65001', "/lib:$fx,$fx\WPF", '/r:System.dll,System.Core.dll,Microsoft.CSharp.dll,System.Web.Extensions.dll'
$engine = "$root\src\Core.cs", "$root\src\Leftovers.cs", "$root\src\Tools.cs", "$root\src\Storage.cs", "$root\src\Memory.cs", "$root\src\Startup.cs"
& "$fx\csc.exe" $common /target:winexe "/out:$root\Uproot.exe" "/win32icon:$ico" "/win32manifest:$root\src\app.manifest" "/resource:$root\src\MainWindow.xaml,MainWindow.xaml" `
  '/r:PresentationFramework.dll,PresentationCore.dll,WindowsBase.dll,System.Xaml.dll,System.Xml.dll,System.Windows.Forms.dll,System.Drawing.dll' $engine "$root\src\UI.cs" "$root\src\AssemblyInfo.cs"
if ($LASTEXITCODE) { exit 1 }
if ($Tests) {
  & "$fx\csc.exe" $common /target:exe "/out:$root\tests\Tests.exe" $engine "$root\tests\Tests.cs"
  if ($LASTEXITCODE) { exit 1 }
  & "$fx\csc.exe" /nologo /target:winexe "/out:$root\tests\DummyUninstall.exe" "$root\tests\DummyUninstall.cs"
  if ($LASTEXITCODE) { exit 1 }
}
if ($Package) {
  $v = (Get-Item "$root\Uproot.exe").VersionInfo.ProductVersion
  $stage = "$root\dist\Uproot"; New-Item -ItemType Directory -Force $stage | Out-Null
  Copy-Item "$root\Uproot.exe", "$root\README.md" $stage -Force
  $zip = "$root\dist\Uproot-$v-portable.zip"
  Compress-Archive -Path $stage -DestinationPath $zip -Force
  $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
  [IO.File]::WriteAllText("$zip.sha256", "$hash  $(Split-Path $zip -Leaf)`n")
  "Packaged $zip"
}
"Built $root\Uproot.exe"
