. (Join-Path $PSScriptRoot 'TestBootstrap.ps1')

Describe 'SecretStore' {
    BeforeEach {
        $script:TestRoot = Join-Path $env:TEMP ('CodexSecretStore.' + [Guid]::NewGuid().ToString('N'))
        [void][IO.Directory]::CreateDirectory($script:TestRoot)
    }

    AfterEach {
        if (Test-Path -LiteralPath $script:TestRoot) {
            Remove-Item -LiteralPath $script:TestRoot -Recurse -Force
        }
    }

    It 'round-trips an API key for the current Windows user' {
        $store = New-TestInstance 'CodexProfileSwitcher.SecretStore' @($script:TestRoot)
        $profileId = [Guid]::NewGuid().ToString('D')
        $key = 'sk-test-user-bound-key-6d24c51a'
        $store.Save($profileId, $key)

        $store.Read($profileId) | Should Be $key
    }

    It 'does not persist the API key in plaintext bytes' {
        $store = New-TestInstance 'CodexProfileSwitcher.SecretStore' @($script:TestRoot)
        $profileId = [Guid]::NewGuid().ToString('D')
        $key = 'sk-secret-plaintext-check-3a17b8ef'
        $store.Save($profileId, $key)
        $secretFiles = @(Get-ChildItem -LiteralPath $script:TestRoot -File -Recurse)

        $secretFiles.Count | Should BeGreaterThan 0
        foreach ($file in $secretFiles) {
            $bytes = [IO.File]::ReadAllBytes($file.FullName)
            (Test-ByteSequence $bytes ([Text.Encoding]::UTF8.GetBytes($key))) | Should Be $false
        }
    }

    It 'binds ciphertext to the profile ID so another profile cannot decrypt it' {
        $store = New-TestInstance 'CodexProfileSwitcher.SecretStore' @($script:TestRoot)
        $firstId = [Guid]::NewGuid().ToString('D')
        $secondId = [Guid]::NewGuid().ToString('D')
        $key = 'sk-profile-bound-key-8c2103f5'
        $store.Save($firstId, $key)

        $store.Read($secondId) | Should Be $null

        $firstCiphertextPath = Join-Path (Join-Path $script:TestRoot 'secrets') ($firstId + '.bin')
        $secondCiphertextPath = Join-Path (Join-Path $script:TestRoot 'secrets') ($secondId + '.bin')
        [IO.File]::Copy($firstCiphertextPath, $secondCiphertextPath)
        $errorMessage = ''
        try { [void]$store.Read($secondId) } catch { $errorMessage = $_.Exception.Message }
        $errorMessage | Should Not BeNullOrEmpty
        $errorMessage | Should Not Match ([Regex]::Escape($key))
        $store.Read($firstId) | Should Be $key
    }

    It 'deletes only the requested profile secret' {
        $store = New-TestInstance 'CodexProfileSwitcher.SecretStore' @($script:TestRoot)
        $firstId = [Guid]::NewGuid().ToString('D')
        $secondId = [Guid]::NewGuid().ToString('D')
        $store.Save($firstId, 'sk-first-secret-2db476c0')
        $store.Save($secondId, 'sk-second-secret-91ba3e24')

        $store.Delete($firstId)

        $store.Read($firstId) | Should Be $null
        $store.Read($secondId) | Should Be 'sk-second-secret-91ba3e24'
    }
}
