. (Join-Path $PSScriptRoot 'TestBootstrap.ps1')

function New-TestJunction {
    param(
        [Parameter(Mandatory = $true)][string]$LinkPath,
        [Parameter(Mandatory = $true)][string]$TargetPath
    )
    $command = 'mklink /J "{0}" "{1}"' -f $LinkPath, $TargetPath
    $output = & $env:ComSpec /d /c $command 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw 'Could not create the temporary directory junction.'
    }
    $script:JunctionPaths += $LinkPath
}

function Remove-TestJunctions {
    for ($index = $script:JunctionPaths.Count - 1; $index -ge 0; $index--) {
        $linkPath = $script:JunctionPaths[$index]
        if (Test-Path -LiteralPath $linkPath) {
            $command = 'rmdir "{0}"' -f $linkPath
            $null = & $env:ComSpec /d /c $command 2>&1
        }
    }
}

function Get-TestRootExceptionType {
    param([Parameter(Mandatory = $true)][System.Management.Automation.ErrorRecord]$ErrorRecord)
    $exception = $ErrorRecord.Exception
    while ($exception.InnerException) { $exception = $exception.InnerException }
    return $exception.GetType().FullName
}

Describe 'ProfileStore' {
    BeforeEach {
        $script:TestRoot = Join-Path $env:TEMP ('CodexProfileStore.' + [Guid]::NewGuid().ToString('N'))
        [void][IO.Directory]::CreateDirectory($script:TestRoot)
        $script:JunctionPaths = @()
    }

    AfterEach {
        Remove-TestJunctions
        if (Test-Path -LiteralPath $script:TestRoot) {
            Remove-Item -LiteralPath $script:TestRoot -Recurse -Force
        }
    }

    It 'round-trips valid non-secret profile metadata' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $profile = New-TestProfile -Name 'Personal ChatGPT' -CodeXHomePath (Join-Path $script:TestRoot 'home')
        $store.Add($profile)

        $loaded = @($store.Load())
        $loaded.Count | Should Be 1
        $loaded[0].Id | Should Be $profile.Id
        $loaded[0].Name | Should Be 'Personal ChatGPT'
        $loaded[0].Kind | Should Be 'ChatGPT'
        $loaded[0].CodeXHome | Should Be $profile.CodeXHome
        $loaded[0].CreatedUtc.ToUniversalTime().ToString('o') | Should Be $profile.CreatedUtc.ToUniversalTime().ToString('o')
        $profile.Id | Should Match '^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$'
    }

    It 'assigns a GUID when adding a profile without an ID' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $profile = New-TestProfile -Id ''
        $store.Add($profile)

        $profile.Id | Should Match '^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$'
        (@($store.Load())[0].Id) | Should Be $profile.Id
    }

    It 'rejects duplicate IDs and blank profile names' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $sameId = [Guid]::NewGuid().ToString('D')
        $first = New-TestProfile -Id $sameId
        $duplicate = New-TestProfile -Id $sameId -Name 'Second profile'
        $list = New-TestProfileList @($first, $duplicate)
        { $store.Save($list) } | Should Throw

        $blank = New-TestProfile -Id ([Guid]::NewGuid().ToString('D')) -Name '   '
        { $store.Add($blank) } | Should Throw
    }

    It 'rejects different profiles with the same normalized home path' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $firstHomePath = Join-Path $script:TestRoot 'homes\shared'
        $secondHomePath = Join-Path $script:TestRoot 'homes\unused\..\SHARED\'
        $first = New-TestProfile -CodeXHomePath $firstHomePath
        $second = New-TestProfile -CodeXHomePath $secondHomePath
        $profiles = New-TestProfileList @($first, $second)

        { $store.Save($profiles) } | Should Throw
    }

    It 'reports malformed metadata without echoing its contents' {
        $secretMarker = 'do-not-leak-this-marker-742df031'
        [IO.File]::WriteAllText((Join-Path $script:TestRoot 'profiles.xml'), ('<Profiles>' + $secretMarker))
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $message = ''
        try { [void]$store.Load() } catch { $message = $_.Exception.Message }

        $message | Should Not BeNullOrEmpty
        $message | Should Not Match ([Regex]::Escape($secretMarker))
    }

    It 'persists active selection and rejects unknown profile IDs without deleting a home' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $homePath = Join-Path $script:TestRoot 'managed-home'
        [void][IO.Directory]::CreateDirectory($homePath)
        [IO.File]::WriteAllText((Join-Path $homePath 'keep.txt'), 'profile data')
        $profile = New-TestProfile -CodeXHomePath $homePath
        $store.Add($profile)
        $store.SetActiveProfileId($profile.Id)

        $secondStore = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $secondStore.GetActiveProfileId() | Should Be $profile.Id
        { $secondStore.SetActiveProfileId([Guid]::NewGuid().ToString('D')) } | Should Throw
        { $secondStore.DeleteManagedProfileData([Guid]::NewGuid().ToString('D')) } | Should Throw
        (Test-Path -LiteralPath (Join-Path $homePath 'keep.txt')) | Should Be $true
    }

    It 'registers a signed-in existing home without changing its files' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $homePath = Join-Path $script:TestRoot 'existing-codex-home'
        [void][IO.Directory]::CreateDirectory((Join-Path $homePath 'sessions'))
        [IO.File]::WriteAllText((Join-Path $homePath 'auth.json'), '{"tokens":"external-placeholder"}')
        [IO.File]::WriteAllText((Join-Path $homePath 'sessions\state.json'), '{"state":1}')
        $before = Get-TestHomeFingerprint $homePath
        $expectedHome = $homePath
        $signedIn = [Func[string, bool]]{ param([string]$candidate) return $candidate -eq $expectedHome }

        $registered = $store.TryRegisterExistingHome($homePath, $signedIn)

        $registered | Should Not BeNullOrEmpty
        $registered.CodeXHome | Should Be $homePath
        $registered.IsExternalHome | Should Be $true
        $registered.Id | Should Match '^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$'
        (Get-TestHomeFingerprint $homePath) | Should Be $before
        (@($store.Load()).Count) | Should Be 1
    }

    It 'returns the existing external profile when the same default home is registered again' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $homePath = Join-Path $script:TestRoot 'existing-default-home'
        [void][IO.Directory]::CreateDirectory($homePath)
        $signedIn = [Func[string, bool]]{ param([string]$candidate) return $true }
        $first = $store.TryRegisterExistingHome($homePath, $signedIn)
        $sameHomeAlias = Join-Path $homePath '.\'

        $second = $store.TryRegisterExistingHome($sameHomeAlias, $signedIn)

        $second.Id | Should Be $first.Id
        $second.Kind | Should Be 'ChatGPT'
        $second.IsExternalHome | Should Be $true
        (@($store.Load()).Count) | Should Be 1
    }

    It 'does not register an existing home when the login check fails' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $homePath = Join-Path $script:TestRoot 'signed-out-home'
        [void][IO.Directory]::CreateDirectory($homePath)
        $signedOut = [Func[string, bool]]{ param([string]$candidate) return $false }

        $result = $store.TryRegisterExistingHome($homePath, $signedOut)

        $result | Should Be $null
        (@($store.Load()).Count) | Should Be 0
    }

    It 'restores a retained existing home with the same identity and kind after a successful check' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $homePath = Join-Path $script:TestRoot 'retained-home'
        [void][IO.Directory]::CreateDirectory($homePath)
        $profile = New-TestProfile -CodeXHomePath $homePath
        $profile.Kind = 'API'
        $store.Add($profile)
        $store.Remove($profile.Id)
        $before = Get-TestHomeFingerprint $homePath
        $restored = $store.TryRegisterExistingHome($homePath, [Func[string,bool]]{ param($candidate) return $true })
        $restored.Id | Should Be $profile.Id
        $restored.Kind | Should Be 'API'
        $restored.IsExternalHome | Should Be $false
        $store.Load().Count | Should Be 1
        (Get-TestHomeFingerprint $homePath) | Should Be $before
    }

    It 'removes only the profile list entry and leaves the home and secret untouched' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $secrets = New-TestInstance 'CodexProfileSwitcher.SecretStore' @($script:TestRoot)
        $homePath = Join-Path $script:TestRoot 'preserved-home'
        [void][IO.Directory]::CreateDirectory($homePath)
        [IO.File]::WriteAllText((Join-Path $homePath 'keep.txt'), 'still here')
        $profile = New-TestProfile -CodeXHomePath $homePath
        $store.Add($profile)
        $secrets.Save($profile.Id, 'test-secret-91e38ab6')

        $store.Remove($profile.Id)

        @($store.Load()).Count | Should Be 0
        (Test-Path -LiteralPath (Join-Path $homePath 'keep.txt')) | Should Be $true
        $secrets.Read($profile.Id) | Should Be 'test-secret-91e38ab6'
    }

    It 'refuses to delete an external home but deletes a managed home explicitly' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $externalHomePath = Join-Path $script:TestRoot 'external-home'
        [void][IO.Directory]::CreateDirectory($externalHomePath)
        [IO.File]::WriteAllText((Join-Path $externalHomePath 'keep.txt'), 'external')
        $external = New-TestProfile -CodeXHomePath $externalHomePath -IsExternalHome $true
        $store.Add($external)

        { $store.DeleteManagedProfileData($external.Id) } | Should Throw
        (Test-Path -LiteralPath (Join-Path $externalHomePath 'keep.txt')) | Should Be $true

        $managedHomePath = Join-Path (Join-Path $script:TestRoot 'homes') 'managed-home'
        [void][IO.Directory]::CreateDirectory((Split-Path $managedHomePath -Parent))
        [void][IO.Directory]::CreateDirectory($managedHomePath)
        [IO.File]::WriteAllText((Join-Path $managedHomePath 'remove.txt'), 'managed')
        $managed = New-TestProfile -CodeXHomePath $managedHomePath
        $store.Add($managed)
        $store.DeleteManagedProfileData($managed.Id)

        (Test-Path -LiteralPath $managedHomePath) | Should Be $false
        (@($store.Load() | Where-Object { $_.Id -eq $managed.Id }).Count) | Should Be 1
    }

    It 'refuses to delete a non-external home outside the manager-owned homes directory' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $unmanagedHomePath = Join-Path $script:TestRoot 'unmanaged-home'
        [void][IO.Directory]::CreateDirectory($unmanagedHomePath)
        [IO.File]::WriteAllText((Join-Path $unmanagedHomePath 'keep.txt'), 'preserve')
        $profile = New-TestProfile -CodeXHomePath $unmanagedHomePath
        $store.Add($profile)

        { $store.DeleteManagedProfileData($profile.Id) } | Should Throw

        (Test-Path -LiteralPath (Join-Path $unmanagedHomePath 'keep.txt')) | Should Be $true
    }

    It 'rejects deletion when the selected managed home is a directory junction' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $homesRoot = Join-Path $script:TestRoot 'homes'
        [void][IO.Directory]::CreateDirectory($homesRoot)
        $targetPath = Join-Path $script:TestRoot 'outside-homes-target'
        [void][IO.Directory]::CreateDirectory($targetPath)
        [IO.File]::WriteAllText((Join-Path $targetPath 'keep.txt'), 'outside managed homes')
        $junctionHomePath = Join-Path $homesRoot 'junction-home'
        New-TestJunction -LinkPath $junctionHomePath -TargetPath $targetPath
        $profile = New-TestProfile -CodeXHomePath $junctionHomePath
        $store.Add($profile)

        $exceptionType = ''
        try { $store.DeleteManagedProfileData($profile.Id) } catch { $exceptionType = Get-TestRootExceptionType $_ }

        $exceptionType | Should Be 'System.InvalidOperationException'
        (Test-Path -LiteralPath (Join-Path $targetPath 'keep.txt')) | Should Be $true
        (Test-Path -LiteralPath $junctionHomePath) | Should Be $true
    }

    It 'rejects a nested junction before deleting content outside the managed home' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $homePath = Join-Path (Join-Path $script:TestRoot 'homes') 'managed-home'
        [void][IO.Directory]::CreateDirectory($homePath)
        [IO.File]::WriteAllText((Join-Path $homePath 'keep.txt'), 'managed home')
        $targetPath = Join-Path $script:TestRoot 'nested-junction-target'
        [void][IO.Directory]::CreateDirectory($targetPath)
        [IO.File]::WriteAllText((Join-Path $targetPath 'outside.txt'), 'outside managed home')
        $junctionPath = Join-Path $homePath 'redirected'
        New-TestJunction -LinkPath $junctionPath -TargetPath $targetPath
        $profile = New-TestProfile -CodeXHomePath $homePath
        $store.Add($profile)

        $exceptionType = ''
        try { $store.DeleteManagedProfileData($profile.Id) } catch { $exceptionType = Get-TestRootExceptionType $_ }

        $exceptionType | Should Be 'System.InvalidOperationException'
        (Test-Path -LiteralPath (Join-Path $targetPath 'outside.txt')) | Should Be $true
        (Test-Path -LiteralPath (Join-Path $homePath 'keep.txt')) | Should Be $true
    }

    It 'rejects a junction in the managed homes path before deleting its target' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $targetHomesRoot = Join-Path $script:TestRoot 'redirected-homes-target'
        $targetHomePath = Join-Path $targetHomesRoot 'selected-home'
        [void][IO.Directory]::CreateDirectory($targetHomePath)
        [IO.File]::WriteAllText((Join-Path $targetHomePath 'keep.txt'), 'redirect target')
        $junctionHomesRoot = Join-Path $script:TestRoot 'homes'
        New-TestJunction -LinkPath $junctionHomesRoot -TargetPath $targetHomesRoot
        $profileHomePath = Join-Path $junctionHomesRoot 'selected-home'
        $profile = New-TestProfile -CodeXHomePath $profileHomePath
        $store.Add($profile)

        $exceptionType = ''
        try { $store.DeleteManagedProfileData($profile.Id) } catch { $exceptionType = Get-TestRootExceptionType $_ }

        $exceptionType | Should Be 'System.InvalidOperationException'
        (Test-Path -LiteralPath (Join-Path $targetHomePath 'keep.txt')) | Should Be $true
    }

    It 'clears active selection when the active profile is removed' {
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:TestRoot)
        $profile = New-TestProfile
        $store.Add($profile)
        $store.SetActiveProfileId($profile.Id)

        $store.Remove($profile.Id)

        $store.GetActiveProfileId() | Should Be $null
    }
}
