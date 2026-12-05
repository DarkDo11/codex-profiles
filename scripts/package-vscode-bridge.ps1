param([Parameter(Mandatory=$true)][string]$OutputPath)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression
$bridgeRoot=Join-Path (Split-Path $PSScriptRoot -Parent) 'src\VsCodeBridge'
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($OutputPath)))
$stream=[IO.File]::Open($OutputPath,[IO.FileMode]::Create,[IO.FileAccess]::Write,[IO.FileShare]::None)
$archive=New-Object IO.Compression.ZipArchive($stream,[IO.Compression.ZipArchiveMode]::Create,$false)
try {
    foreach($file in Get-ChildItem -LiteralPath $bridgeRoot -File -Recurse) {
        $relative=$file.FullName.Substring($bridgeRoot.Length+1).Replace('\','/')
        $entry=$archive.CreateEntry($relative,[IO.Compression.CompressionLevel]::Optimal)
        $output=$entry.Open()
        $input=[IO.File]::OpenRead($file.FullName)
        try {$input.CopyTo($output)} finally {$input.Dispose();$output.Dispose()}
    }
} finally {$archive.Dispose();$stream.Dispose()}
