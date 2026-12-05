$ErrorActionPreference = 'Stop'

$script:ProductionSourceRoot = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\CodexProfileSwitcher'
$script:TestAssemblyPath = Join-Path $env:TEMP ('CodexProfileSwitcher.Tests.' + [Guid]::NewGuid().ToString('N') + '.dll')
$sourceFiles = @()
if (Test-Path -LiteralPath $script:ProductionSourceRoot) {
    $sourceFiles = @(Get-ChildItem -LiteralPath $script:ProductionSourceRoot -Filter '*.cs' -Recurse | Select-Object -ExpandProperty FullName)
}

if ($sourceFiles.Count -gt 0) {
    $compilerCandidates = @(
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
    )
    $compiler = $compilerCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $compiler) {
        throw 'The .NET Framework C# compiler is not installed.'
    }

    $compilerArguments = @(
        '/nologo',
        '/codepage:65001',
        '/target:library',
        ('/out:' + $script:TestAssemblyPath),
        ('/resource:' + (Join-Path (Split-Path $PSScriptRoot -Parent) 'assets\codex-profiles.ico') + ',CodexProfileSwitcher.AppIcon.ico'),
        '/reference:System.dll',
        '/reference:System.Xml.dll',
        '/reference:System.Security.dll',
        '/reference:System.Web.Extensions.dll',
        '/reference:System.Windows.Forms.dll',
        '/reference:System.Drawing.dll'
    ) + $sourceFiles
    $bridgePackage = [IO.Path]::ChangeExtension($script:TestAssemblyPath,'.vsix')
    & (Join-Path (Split-Path $PSScriptRoot -Parent) 'scripts\package-vscode-bridge.ps1') -OutputPath $bridgePackage
    $compilerArguments += ('/resource:' + $bridgePackage + ',CodexProfileSwitcher.VsCodeBridge.vsix')
    $compilerArguments += ('/resource:' + (Join-Path (Split-Path $PSScriptRoot -Parent) 'src\VsCodeBridge\extension\extension.js') + ',CodexProfileSwitcher.VsCodeBridge.js')
    $compilerOutput = & $compiler $compilerArguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw ('Could not compile the Codex Profile Switcher test assembly: ' + ($compilerOutput -join [Environment]::NewLine))
    }
    [void][Reflection.Assembly]::LoadFrom($script:TestAssemblyPath)
}

function Get-TestType {
    param([Parameter(Mandatory = $true)][string]$Name)
    foreach ($assembly in [AppDomain]::CurrentDomain.GetAssemblies()) {
        $type = $assembly.GetType($Name, $false)
        if ($type) { return $type }
    }
    return $null
}

function New-TestInstance {
    param(
        [Parameter(Mandatory = $true)][string]$TypeName,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][object[]]$Arguments
    )
    $type = Get-TestType $TypeName
    if (-not $type) {
        throw ("Required production type '{0}' is not compiled." -f $TypeName)
    }
    return New-Object -TypeName $type.FullName -ArgumentList $Arguments
}

function New-TestProfile {
    param(
        [string]$Name = 'Test profile',
        [string]$Id = [Guid]::NewGuid().ToString('D'),
        [string]$CodeXHomePath = (Join-Path $env:TEMP ('CodexHome.' + [Guid]::NewGuid().ToString('N'))),
        [bool]$IsExternalHome = $false
    )
    $profileType = Get-TestType 'CodexProfileSwitcher.Profile'
    if (-not $profileType) {
        throw "Required production type 'CodexProfileSwitcher.Profile' is not compiled."
    }
    $profile = [Activator]::CreateInstance($profileType)
    $profile.Id = $Id
    $profile.Name = $Name
    $profile.Kind = 'ChatGPT'
    $profile.CodeXHome = $CodeXHomePath
    $profile.ProviderName = ''
    $profile.BaseUrl = ''
    $profile.Model = ''
    $profile.CreatedUtc = [DateTime]::UtcNow
    $profile.IsExternalHome = $IsExternalHome
    return $profile
}

function New-TestProfileList {
    param([Parameter(Mandatory = $true)][object[]]$Profiles)
    $profileType = Get-TestType 'CodexProfileSwitcher.Profile'
    if (-not $profileType) {
        throw "Required production type 'CodexProfileSwitcher.Profile' is not compiled."
    }
    $listType = [System.Collections.Generic.List``1].MakeGenericType(@($profileType))
    $list = [Activator]::CreateInstance($listType)
    foreach ($profile in $Profiles) { [void]$list.Add($profile) }
    return ,$list
}

function Get-TestHomeFingerprint {
    param([Parameter(Mandatory = $true)][string]$Path)
    $records = @()
    foreach ($file in (Get-ChildItem -LiteralPath $Path -File -Recurse | Sort-Object FullName)) {
        $relativePath = $file.FullName.Substring($Path.TrimEnd('\').Length).TrimStart('\')
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        $records += ($relativePath + '|' + $file.Length + '|' + $hash)
    }
    return ($records -join "`n")
}

function Test-ByteSequence {
    param([byte[]]$Haystack, [byte[]]$Needle)
    if ($Needle.Length -eq 0 -or $Needle.Length -gt $Haystack.Length) { return $false }
    for ($start = 0; $start -le $Haystack.Length - $Needle.Length; $start++) {
        $match = $true
        for ($offset = 0; $offset -lt $Needle.Length; $offset++) {
            if ($Haystack[$start + $offset] -ne $Needle[$offset]) { $match = $false; break }
        }
        if ($match) { return $true }
    }
    return $false
}
