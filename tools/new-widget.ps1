<#
.SYNOPSIS
  Legt ein neues Widget aus der Vorlage templates/widget an.

.EXAMPLE
  ./tools/new-widget.ps1 -Type mein-widget -Name "Mein Widget"

  Erzeugt web/widgets/mein-widget/ mit widget.json, index.html und icon.svg.
  Laeuft Xeneon Deck aus dem Quellordner (dotnet run), erscheint das Widget sofort unter "+ Widget".
#>
param(
  [Parameter(Mandatory = $true)]
  [ValidatePattern('^[a-z0-9][a-z0-9-]*$')]
  [string] $Type,

  [Parameter(Mandatory = $true)]
  [string] $Name
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$template = Join-Path $root 'templates\widget'
$target = Join-Path $root "web\widgets\$Type"

if (Test-Path $target) { throw "web/widgets/$Type gibt es schon." }

Copy-Item $template $target -Recurse

# __NAME__ ersetzen, als UTF-8 ohne BOM speichern
$utf8 = New-Object System.Text.UTF8Encoding($false)
foreach ($file in Get-ChildItem $target -File -Include *.json, *.html -Recurse) {
  $text = [IO.File]::ReadAllText($file.FullName, $utf8)
  $escaped = if ($file.Extension -eq '.json') { $Name.Replace('\', '\\').Replace('"', '\"') } else { [System.Net.WebUtility]::HtmlEncode($Name) }
  [IO.File]::WriteAllText($file.FullName, $text.Replace('__NAME__', $escaped), $utf8)
}

Write-Host "Widget angelegt: web/widgets/$Type"
Write-Host "Naechste Schritte: widget.json (Name, Beschreibung, Eigenschaften) und index.html anpassen. Doku: docs/WIDGETS.md"
