$ErrorActionPreference = 'Stop'
$executable = Join-Path $PSScriptRoot 'CodexProfileSwitcher.exe'
if (-not (Test-Path -LiteralPath $executable)) { throw 'Extract the release ZIP before running Install.ps1.' }
$installRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CodexProfileSwitcher\app'
[void][IO.Directory]::CreateDirectory($installRoot)
$installed = Join-Path $installRoot 'CodexProfileSwitcher.exe'
if ([IO.Path]::GetFullPath($executable) -ne [IO.Path]::GetFullPath($installed)) {
    Copy-Item -LiteralPath $executable -Destination $installed -Force
}
$desktop = [Environment]::GetFolderPath('Desktop')
if ([String]::IsNullOrWhiteSpace($desktop)) { throw 'Windows Desktop folder is unavailable.' }
$shell = New-Object -ComObject WScript.Shell
try {
    $shortcut = $shell.CreateShortcut((Join-Path $desktop 'Codex Profiles.lnk'))
    $shortcut.TargetPath = $installed
    $shortcut.WorkingDirectory = $installRoot
    $shortcut.IconLocation = $installed + ',0'
    $shortcut.Description = 'Codex profiles for Windows'
    $shortcut.Save()
} finally {
    if ($shortcut) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut) }
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)
}
Start-Process -FilePath $installed
Write-Output $installed
