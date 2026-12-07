<#
.SYNOPSIS
  Legt ein neues Widget aus der Vorlage templates/widget an.

.EXAMPLE
  ./tools/new-widget.ps1 -Type mein-widget -Name "Mein Widget" -User

  Erzeugt %APPDATA%\XeneonDeck\widgets\mein-widget\ mit widget.json, index.html und icon.svg.
  Das ist der Ordner fuer eigene Widgets: Xeneon Deck zeigt es sofort unter "+ Widget", ohne Neustart
  und ohne den Quellcode anzufassen.

.EXAMPLE
  ./tools/new-widget.ps1 -Type mein-widget -Name "Mein Widget"

  Erzeugt web/widgets/mein-widget/ im Repository (fuer Widgets, die mit Xeneon Deck ausgeliefert werden).
  Laeuft Xeneon Deck aus dem Quellordner (dotnet run), erscheint es sofort unter "+ Widget".
#>
param(
  [Parameter(Mandatory = $true)]
  [ValidatePattern('^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$')]   # wie WidgetCatalog.IsValidType
  [string] $Type,

  [Parameter(Mandatory = $true)]
  [string] $Name,

  # Im Ordner fuer eigene Widgets (%APPDATA%\XeneonDeck\widgets) statt in web/widgets anlegen
  [switch] $User
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$template = Join-Path $root 'templates\widget'
$base = if ($User) { Join-Path $env:APPDATA 'XeneonDeck\widgets' } else { Join-Path $root 'web\widgets' }
$target = Join-Path $base $Type

if (Test-Path $target) { throw "$target gibt es schon." }
if (-not $User -and (Test-Path (Join-Path $env:APPDATA "XeneonDeck\widgets\$Type"))) {
  Write-Warning "Unter %APPDATA%\XeneonDeck\widgets gibt es schon ein Widget '$Type'. Das mitgelieferte hat Vorrang."
}

New-Item -ItemType Directory -Force $base | Out-Null
Copy-Item $template $target -Recurse

# __NAME__ ersetzen, als UTF-8 ohne BOM speichern
$utf8 = New-Object System.Text.UTF8Encoding($false)
foreach ($file in Get-ChildItem $target -File -Include *.json, *.html -Recurse) {
  $text = [IO.File]::ReadAllText($file.FullName, $utf8)
  $escaped = if ($file.Extension -eq '.json') { $Name.Replace('\', '\\').Replace('"', '\"') } else { [System.Net.WebUtility]::HtmlEncode($Name) }
  $text = $text.Replace('__NAME__', $escaped)
  if ($User -and $file.Name -eq 'widget.json') {
    # Ausserhalb des Repositorys passt der relative Schema-Pfad nicht mehr: auf das Schema im Repository zeigen
    $schema = ([Uri](Join-Path $root 'web\shared\widget.schema.json')).AbsoluteUri
    $text = $text.Replace('"../../shared/widget.schema.json"', '"' + $schema + '"')
  }
  [IO.File]::WriteAllText($file.FullName, $text, $utf8)
}

Write-Host "Widget angelegt: $target"
Write-Host "Naechste Schritte: widget.json (Name, Beschreibung, Eigenschaften) und index.html anpassen. Doku: docs/WIDGETS.md"
Write-Host "Pruefen: node tools/check-web.js `"$base`""
