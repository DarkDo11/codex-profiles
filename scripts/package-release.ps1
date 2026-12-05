param([string]$Version = '1.0.0')
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Use a semantic version such as 1.0.0.' }
$repositoryRoot = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $repositoryRoot 'dist'
$executable = Join-Path $dist 'CodexProfileSwitcher.exe'
if (-not (Test-Path -LiteralPath $executable)) { throw 'Build the EXE before packaging a release.' }
Add-Type -AssemblyName System.IO.Compression
$archivePath = Join-Path $dist ('CodexProfiles-v' + $Version + '-windows.zip')
$stream = [IO.File]::Open($archivePath,[IO.FileMode]::Create,[IO.FileAccess]::Write,[IO.FileShare]::None)
$archive = New-Object IO.Compression.ZipArchive($stream,[IO.Compression.ZipArchiveMode]::Create,$false)
try {
    foreach ($item in @(
        @{Source=$executable;Name='CodexProfileSwitcher.exe'},
        @{Source=(Join-Path $repositoryRoot 'scripts\install-release.ps1');Name='Install.ps1'},
        @{Source=(Join-Path $repositoryRoot 'LICENSE');Name='LICENSE'}
    )) {
        $entry = $archive.CreateEntry($item.Name,[IO.Compression.CompressionLevel]::Optimal)
        $output = $entry.Open(); $input = [IO.File]::OpenRead($item.Source)
        try { $input.CopyTo($output) } finally { $input.Dispose(); $output.Dispose() }
    }
} finally { $archive.Dispose(); $stream.Dispose() }
$lines = foreach ($file in @($executable,$archivePath)) {
    (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($file)
}
[IO.File]::WriteAllLines((Join-Path $dist 'SHA256SUMS.txt'),$lines,(New-Object Text.UTF8Encoding($false)))
Write-Output $archivePath
