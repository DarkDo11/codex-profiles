$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path $PSScriptRoot -Parent
$builtApp = Join-Path $repositoryRoot 'dist\CodexProfileSwitcher.exe'
if (-not (Test-Path -LiteralPath $builtApp -PathType Leaf)) {
    & (Join-Path $PSScriptRoot 'build.ps1') | Out-Null
}
$installRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CodexProfileSwitcher\app'
[void][IO.Directory]::CreateDirectory($installRoot)
$installedApp = Join-Path $installRoot 'CodexProfileSwitcher.exe'
Copy-Item -LiteralPath $builtApp -Destination $installedApp -Force
$desktop = [Environment]::GetFolderPath('Desktop')
if ([string]::IsNullOrWhiteSpace($desktop)) { throw 'Windows Desktop folder is unavailable.' }
$shell = New-Object -ComObject WScript.Shell
try {
    $shortcut = $shell.CreateShortcut((Join-Path $desktop 'Codex Profiles.lnk'))
    $shortcut.TargetPath = $installedApp
    $shortcut.WorkingDirectory = $installRoot
    $shortcut.IconLocation = $installedApp + ',0'
    $shortcut.Description = 'Codex profiles for Windows'
    $shortcut.Save()
} finally {
    if ($shortcut) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut) }
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)
}
Write-Output $installedApp
