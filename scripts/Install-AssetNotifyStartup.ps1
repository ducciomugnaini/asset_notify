$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $repoRoot 'publish\AssetNotify.exe'

if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw "Eseguibile non trovato: $exe"
}

$startup = [Environment]::GetFolderPath('Startup')
$linkPath = Join-Path $startup 'AssetNotify.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($linkPath)
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = Split-Path $exe
$shortcut.Save()

Write-Output "Collegamento creato: $linkPath"
Write-Output "Eseguibile configurato: $exe"
