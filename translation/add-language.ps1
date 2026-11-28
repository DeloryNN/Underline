# Adds a translation language by downloading Mozilla's free Firefox Translations models.
# Usage:  .\add-language.ps1 de       (German: de->en and en->de models)
#         .\add-language.ps1 -List    (shows the languages that can be downloaded)
# Restart Underline afterwards; the new language appears in the "Translation language" menu.
# Other language pairs are translated through English.
param([string]$Language, [switch]$List)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$modelsDir = Join-Path $PSScriptRoot 'models'
$records = (Invoke-RestMethod 'https://firefox.settings.services.mozilla.com/v1/buckets/main/collections/translations-models/records').data
$cdn = 'https://firefox-settings-attachments.cdn.mozilla.net/'

# Newest stable version for each direction (skips test versions such as a1, b1)
function Get-Latest($from, $to) {
    $r = $records | ? { $_.fromLang -eq $from -and $_.toLang -eq $to -and $_.version -match '^\d+(\.\d+)*$' }
    if (-not $r) { return @() }
    $newest = ($r | % { [version]($_.version + '.0') } | Sort -Descending | Select -First 1)
    return $r | ? { [version]($_.version + '.0') -eq $newest }
}

if ($List -or -not $Language) {
    $langs = $records | ? { $_.toLang -eq 'en' } | % fromLang | Sort -Unique
    "Available languages: " + ($langs -join ', ')
    return
}

foreach ($dir in @(@($Language, 'en'), @('en', $Language))) {
    $files = Get-Latest $dir[0] $dir[1]
    $name = $dir[0] + $dir[1]
    if (-not $files) { "No model for $name, skipped."; continue }
    $target = Join-Path $modelsDir $name
    New-Item -ItemType Directory -Force $target | Out-Null
    foreach ($f in $files) {
        $path = Join-Path $target $f.name
        if ((Test-Path $path) -and (Get-FileHash $path -Algorithm SHA256).Hash.ToLower() -eq $f.attachment.hash) { "$($f.name) already present"; continue }
        "Downloading $($f.name) ({0:0.0} MB)..." -f ($f.attachment.size / 1MB)
        Invoke-WebRequest ($cdn + $f.attachment.location) -OutFile $path -UseBasicParsing
        if ((Get-FileHash $path -Algorithm SHA256).Hash.ToLower() -ne $f.attachment.hash) { Remove-Item $path; throw "$($f.name) is corrupted" }
    }
    "$name ready (version $($files[0].version))."
}
