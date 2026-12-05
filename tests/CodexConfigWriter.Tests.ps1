. (Join-Path $PSScriptRoot 'TestBootstrap.ps1')

Describe 'CodexConfigWriter and token helper' {
    BeforeEach {
        $script:root = Join-Path $TestDrive ([Guid]::NewGuid().ToString('N'))
        $script:profile = New-TestProfile -CodeXHomePath (Join-Path $script:root 'homes\account')
        $script:profile.Kind = 'API'
        $script:profile.ProviderName = "Provider`"\name`nnext"
        $script:profile.BaseUrl = 'https://example.test/v1?x="quoted"'
        $script:profile.Model = "model`"`tname"
    }
    It 'writes a Responses provider with safely quoted command auth and no plaintext key' {
        $writer = New-TestInstance 'CodexProfileSwitcher.CodexConfigWriter' @()
        $secrets = New-TestInstance 'CodexProfileSwitcher.SecretStore' @($script:root)
        $secrets.Save($script:profile.Id, 'sk-never-in-config')
        $path = $writer.WriteApiProfile($script:profile, 'C:\Program Files\Switcher.exe')
        $path | Should Be (Join-Path $script:profile.CodeXHome 'config.toml')
        $config = [IO.File]::ReadAllText($path)
        $config | Should Match 'model = "model\\"\\tname"'
        $config | Should Match 'model_provider = "profile_'
        $config | Should Match 'name = "Provider\\"\\\\name\\nnext"'
        $config | Should Match 'base_url = "https://example.test/v1\?x=\\"quoted\\""'
        $config | Should Match 'wire_api = "responses"'
        $config | Should Match '\[model_providers\.profile_[a-f0-9]+\.auth\]'
        $config | Should Match 'command = "C:\\\\Program Files\\\\Switcher.exe"'
        $config | Should Match ('args = \["token", "' + $script:profile.Id + '"\]')
        $config | Should Match 'timeout_ms = 5000'
        $config | Should Match 'refresh_interval_ms = 300000'
        $config | Should Not Match 'sk-never-in-config|env_key|experimental_bearer_token|requires_openai_auth'
    }
    It 'encodes all TOML control characters without injecting syntax' {
        $type = Get-TestType 'CodexProfileSwitcher.CodexConfigWriter'
        $type | Should Not BeNullOrEmpty
        if ($type) {
            $type::EncodeTomlString("a`0`b`t`n`v`f`r" + [char]31 + [char]127 + '"\') | Should Be '"a\u0000\b\t\n\u000B\f\r\u001F\u007F\"\\"'
        }
    }
    It 'prints exactly a registered API key and refuses orphaned or non-API secrets' {
        $store = New-TestInstance 'CodexProfileSwitcher.SecretStore' @($script:root)
        $profiles = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:root)
        $profiles.Add($script:profile)
        $store.Save($script:profile.Id, 'sk-exact-key')
        $type = Get-TestType 'CodexProfileSwitcher.TokenCommand'
        $type | Should Not BeNullOrEmpty
        if ($type) {
            $out = New-Object IO.StringWriter; $err = New-Object IO.StringWriter
            $type::Run($script:profile.Id, $store, $out, $err) | Should Be 0
            $out.ToString() | Should Be 'sk-exact-key'
            $err.ToString() | Should Be ''
            $script:profile.Kind = 'ChatGPT'; $profiles.Save((New-TestProfileList @($script:profile)))
            $orphanId = [Guid]::NewGuid().ToString('D')
            $store.Save($orphanId, 'sk-orphan-key')
            foreach ($id in @($script:profile.Id, $orphanId, [Guid]::NewGuid().ToString('D'), '../bad')) {
                $out = New-Object IO.StringWriter; $err = New-Object IO.StringWriter
                $type::Run($id, $store, $out, $err) | Should Not Be 0
                $out.ToString() | Should Be ''
                $err.ToString() | Should Not BeNullOrEmpty
                $err.ToString() | Should Not Match 'sk-exact-key|sk-orphan-key'
            }
        }
    }
    It 'serves the token from an isolated WinExe child while the GUI mutex is held' {
        $executable = Join-Path $TestDrive 'IsolatedSwitcher.exe'
        $entryPath = Join-Path $TestDrive 'IsolatedEntry.cs'
        [IO.File]::WriteAllText($entryPath, @'
using System;
public static class IsolatedEntry {
    [STAThread]
    public static int Main(string[] args) {
        return CodexProfileSwitcher.Program.Run(args, Environment.GetEnvironmentVariable("CPS_TEST_STORAGE"));
    }
}
'@)
        $productionAssembly = (Get-TestType 'CodexProfileSwitcher.Program').Assembly.Location
        Copy-Item -LiteralPath $productionAssembly -Destination $TestDrive
        $arguments = @('/nologo', '/codepage:65001', '/target:winexe', ('/out:' + $executable),
            ('/reference:' + $productionAssembly), $entryPath)
        $compilerOutput = & $compiler $arguments 2>&1
        $LASTEXITCODE | Should Be 0
        if ($LASTEXITCODE -ne 0) { throw ($compilerOutput -join [Environment]::NewLine) }
        $productionRegistry = Join-Path $env:LOCALAPPDATA 'CodexProfileSwitcher\profiles.xml'
        $registryBefore = if (Test-Path -LiteralPath $productionRegistry) { (Get-FileHash -LiteralPath $productionRegistry).Hash } else { 'absent' }
        $guardType = Get-TestType 'CodexProfileSwitcher.GuiInstanceGuard'
        $guardType | Should Not Be $null
        $guard = $guardType::TryAcquire()
        $guard | Should Not Be $null
        $root = $script:root
        $profiles = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($root)
        $secrets = New-TestInstance 'CodexProfileSwitcher.SecretStore' @($root)
        $p = New-TestProfile -CodeXHomePath (Join-Path $root ('homes\test-' + [Guid]::NewGuid().ToString('N')))
        $p.Kind = 'API'
        $p.ProviderName = 'Test provider'; $p.Model = 'test-model'; $p.BaseUrl = 'https://example.test/v1'
        try {
            $key = 'sk-雪-ключ-"quoted"-\backslash-[]{}=#.,;'
            $profiles.Add($p); $secrets.Save($p.Id, $key)
            $secrets.Read($p.Id) | Should Be $key
            $writer = New-TestInstance 'CodexProfileSwitcher.CodexConfigWriter' @()
            $configPath = $writer.WriteApiProfile($p, $executable)
            foreach ($path in @((Join-Path $root 'profiles.xml'),$configPath)) {
                [IO.File]::ReadAllText($path).Contains($key) | Should Be $false
            }
            $cipher = [IO.File]::ReadAllBytes((Join-Path $root ('secrets\' + $p.Id + '.bin')))
            (Test-ByteSequence $cipher ([Text.Encoding]::UTF8.GetBytes($key))) | Should Be $false
            $runner = New-TestInstance 'CodexProfileSwitcher.ProcessRunner' @()
            $info = New-Object Diagnostics.ProcessStartInfo -ArgumentList @($executable, ('token ' + $p.Id))
            $info.EnvironmentVariables['CPS_TEST_STORAGE'] = $root
            $result = $runner.Run($info)
            $result.ExitCode | Should Be 0
            $result.StandardOutput | Should Be $key
            $result.StandardError | Should Be ''
            $registryAfter = if (Test-Path -LiteralPath $productionRegistry) { (Get-FileHash -LiteralPath $productionRegistry).Hash } else { 'absent' }
            $registryAfter | Should Be $registryBefore
        } finally { $guard.Dispose() }
    }
}
