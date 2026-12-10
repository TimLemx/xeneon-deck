<#
.SYNOPSIS
  Zeichnet das App-Symbol (EXE, Tray, Fenster) neu: src/XeneonDeck/App/XeneonDeck.ico.

.DESCRIPTION
  Motiv: der Edge als breite Leiste mit Akzentrahmen, links eine Kachel in der Akzentfarbe, rechts zwei Zeilen.
  Ab 32 px liegt die Leiste auf einer dunklen Platte (Startmenue, Explorer); kleiner fuellt sie die Breite
  (Tray, Titelleiste), damit sie bei 16 px noch erkennbar ist. Farben wie in web/shared/widget.css.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools/make-icon.ps1
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$out = Join-Path $PSScriptRoot '..\src\XeneonDeck\App\XeneonDeck.ico'
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256

$navy   = [System.Drawing.Color]::FromArgb(11, 21, 38)     # Kachel-Hintergrund der Widgets
$plate  = [System.Drawing.Color]::FromArgb(20, 33, 56)
$accent = [System.Drawing.Color]::FromArgb(124, 156, 255)
$light  = [System.Drawing.Color]::FromArgb(232, 236, 245)

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  $d = [Math]::Min($r * 2, [Math]::Min($w, $h))
  $p.AddArc($x, $y, $d, $d, 180, 90)
  $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
  $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
  $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
  $p.CloseFigure()
  return $p
}

function New-IconPng([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'
  $g.PixelOffsetMode = 'HighQuality'
  $g.Clear([System.Drawing.Color]::Transparent)

  if ($s -ge 32) {
    # Platte, darauf die Leiste
    $k = $s / 256.0
    $pl = New-RoundRect (8 * $k) (8 * $k) (240 * $k) (240 * $k) (52 * $k)
    $g.FillPath((New-Object System.Drawing.SolidBrush $plate), $pl)
    $bx = 30 * $k; $by = 86 * $k; $bw = 196 * $k; $bh = 84 * $k; $br = 20 * $k
    $stroke = [Math]::Max(2.0, 11 * $k)
  } else {
    # Klein: Leiste ueber die ganze Breite
    $stroke = [Math]::Max(1.5, $s / 11.0)
    $bx = $stroke / 2; $bw = $s - $stroke
    $bh = [Math]::Round($s * 0.56); $by = ($s - $bh) / 2; $br = $s * 0.16
  }
  $bar = New-RoundRect $bx $by $bw $bh $br
  $g.FillPath((New-Object System.Drawing.SolidBrush $navy), $bar)
  $g.DrawPath((New-Object System.Drawing.Pen $accent, $stroke), $bar)

  # Inhalt: Kachel links (Akzent), zwei Zeilen rechts
  $ix = $bx + $stroke / 2; $iw = $bw - $stroke; $iy = $by + $stroke / 2; $ih = $bh - $stroke
  $pad = [Math]::Max(1.5, $ih * 0.22)
  $tileW = $iw * 0.27; $tileH = $ih - 2 * $pad
  $tx = $ix + $iw * 0.1
  $g.FillPath((New-Object System.Drawing.SolidBrush $accent), (New-RoundRect $tx ($iy + $pad) $tileW $tileH ([Math]::Max(0.5, $tileH * 0.14))))
  $lx = $tx + $tileW + $iw * 0.09
  $lh = [Math]::Max(1.5, $tileH * 0.24)
  $lb = New-Object System.Drawing.SolidBrush $light
  $g.FillRectangle($lb, [single]$lx, [single]($iy + $pad), [single]($ix + $iw * 0.9 - $lx), [single]$lh)
  if ($s -ge 24) {
    $g.FillRectangle($lb, [single]$lx, [single]($iy + $pad + $tileH * 0.5), [single](($ix + $iw * 0.9 - $lx) * 0.6), [single]$lh)
  }

  $g.Dispose()
  $ms = New-Object System.IO.MemoryStream
  $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()
  return ,$ms.ToArray()
}

# ICO-Datei: Kopf, Verzeichnis, dann die PNG-Bilder
$images = $sizes | ForEach-Object { ,(New-IconPng $_) }
$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $s = $sizes[$i]; $len = $images[$i].Length
  $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256)); $w.Write([byte]0); $w.Write([byte]0)
  $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$len); $w.Write([uint32]$offset)
  $offset += $len
}
foreach ($img in $images) { $w.Write($img) }
$w.Dispose()
Write-Output "Geschrieben: $out ($($sizes -join ', ') px)"
