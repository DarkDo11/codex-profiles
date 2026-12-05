$ErrorActionPreference = 'Stop'

$repositoryRoot = Split-Path $PSScriptRoot -Parent
$sourceRoot = Join-Path $repositoryRoot 'src\CodexProfileSwitcher'
$sourceFiles = @(Get-ChildItem -LiteralPath $sourceRoot -Filter '*.cs' -Recurse | Select-Object -ExpandProperty FullName)
if ($sourceFiles.Count -eq 0) {
    throw 'No Codex Profile Switcher source files were found.'
}

$compilerCandidates = @(
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
)
$compiler = $compilerCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $compiler) {
    throw 'The .NET Framework C# compiler is not installed.'
}

$distRoot = Join-Path $repositoryRoot 'dist'
[void][IO.Directory]::CreateDirectory($distRoot)
$outputPath = Join-Path $distRoot 'CodexProfileSwitcher.exe'
$iconPath = Join-Path $repositoryRoot 'assets\codex-profiles.ico'
$bridgePackage = Join-Path $distRoot 'codex-profiles-bridge.vsix'
& (Join-Path $PSScriptRoot 'package-vscode-bridge.ps1') -OutputPath $bridgePackage
$compilerArguments = @(
    '/nologo',
    '/codepage:65001',
    '/target:winexe',
    '/optimize+',
    ('/out:' + $outputPath),
    ('/win32icon:' + $iconPath),
    ('/resource:' + $iconPath + ',CodexProfileSwitcher.AppIcon.ico'),
    '/reference:System.dll',
    '/reference:System.Xml.dll',
    '/reference:System.Security.dll',
    '/reference:System.Web.Extensions.dll',
    '/reference:System.Windows.Forms.dll',
    '/reference:System.Drawing.dll'
    ('/resource:' + $bridgePackage + ',CodexProfileSwitcher.VsCodeBridge.vsix')
    ('/resource:' + (Join-Path $repositoryRoot 'src\VsCodeBridge\extension\extension.js') + ',CodexProfileSwitcher.VsCodeBridge.js')
) + $sourceFiles
$compilerOutput = & $compiler $compilerArguments 2>&1
if ($LASTEXITCODE -ne 0) {
    throw ('Codex Profile Switcher build failed: ' + ($compilerOutput -join [Environment]::NewLine))
}

Write-Output $outputPath
