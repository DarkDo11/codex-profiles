. (Join-Path $PSScriptRoot 'TestBootstrap.ps1')

if (-not (Get-TestType 'LoginProcessStub')) {
    Add-Type -ReferencedAssemblies @((Get-TestType 'CodexProfileSwitcher.IProcessRunner').Assembly.Location, 'System.dll') -TypeDefinition @'
using System;
using System.Diagnostics;
using CodexProfileSwitcher;
public sealed class LoginProcessStub : IProcessRunner {
    public ProcessStartInfo LoginInfo;
    public ProcessStartInfo StatusInfo;
    public int LoginExitCode;
    public int StatusExitCode;
    public bool StatusCanceled;
    public bool ThrowOnStart;
    public bool ThrowOnStatus;
    public Process Start(ProcessStartInfo info) {
        LoginInfo = info;
        if (ThrowOnStart) throw new InvalidOperationException("secret-sensitive-detail");
        ProcessStartInfo child = new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec"), "/d /c exit /b " + LoginExitCode);
        child.CreateNoWindow = true; child.UseShellExecute = false;
        return Process.Start(child);
    }
    public ProcessResult Run(ProcessStartInfo info) {
        StatusInfo = info;
        if (ThrowOnStatus) throw new InvalidOperationException("secret-sensitive-detail");
        return new ProcessResult { ExitCode = StatusExitCode, Canceled = StatusCanceled,
            StandardOutput = "sensitive-status-output", StandardError = "sensitive-status-error" };
    }
}
'@
}

Describe 'CodexLogin' {
    BeforeEach {
        $script:p = New-TestProfile -CodeXHomePath (Join-Path $TestDrive 'isolated-account')
        $script:runner = New-Object LoginProcessStub
    }
    It 'uses a separate visible browser login process and checks status in the same home' {
        $login = New-TestInstance 'CodexProfileSwitcher.CodexLogin' @($script:runner)
        $result = $login.Start('C:\Codex\codex.exe', $script:p)
        $result.Success | Should Be $true
        $result.Status.IsSignedIn | Should Be $true
        $script:runner.LoginInfo.FileName | Should Be 'C:\Codex\codex.exe'
        $script:runner.LoginInfo.Arguments | Should Be 'login'
        $script:runner.LoginInfo.UseShellExecute | Should Be $false
        $script:runner.LoginInfo.CreateNoWindow | Should Be $false
        $script:runner.LoginInfo.RedirectStandardOutput | Should Be $false
        $script:runner.LoginInfo.EnvironmentVariables['CODEX_HOME'] | Should Be $script:p.CodeXHome
        $script:runner.StatusInfo.Arguments | Should Be 'login status'
        $script:runner.StatusInfo.EnvironmentVariables['CODEX_HOME'] | Should Be $script:p.CodeXHome
        $script:runner.StatusInfo.CreateNoWindow | Should Be $true
        (Test-Path -LiteralPath $script:p.CodeXHome -PathType Container) | Should Be $true
    }
    It 'does not claim success just because the login process exits successfully' {
        $script:runner.StatusExitCode = 1
        $login = New-TestInstance 'CodexProfileSwitcher.CodexLogin' @($script:runner)
        $result = $login.Start('codex.exe', $script:p)
        $result.Success | Should Be $false
        $result.Status.IsSignedIn | Should Be $false
    }
    It 'does not claim sign-in after failure or cancellation even if a status could succeed' {
        $login = New-TestInstance 'CodexProfileSwitcher.CodexLogin' @($script:runner)
        foreach ($code in @(1, -1073741510)) {
            $script:runner.LoginExitCode = $code
            $result = $login.Start('codex.exe', $script:p)
            $result.Success | Should Be $false
            $result.Status.IsSignedIn | Should Be $false
            $result.Canceled | Should Be ($code -eq -1073741510)
        }
    }
    It 'returns safe signed-out results when process launch or status fails' {
        $login = New-TestInstance 'CodexProfileSwitcher.CodexLogin' @($script:runner)
        $script:runner.ThrowOnStart = $true
        $result = $login.Start('codex.exe', $script:p)
        $result.Success | Should Be $false
        $result.Message | Should Not Match 'secret-sensitive-detail|sensitive-status'
        $script:runner.ThrowOnStatus = $true
        $login.CheckStatus('codex.exe', $script:p).IsSignedIn | Should Be $false
        $script:runner.ThrowOnStatus = $false; $script:runner.StatusCanceled = $true
        $login.CheckStatus('codex.exe', $script:p).IsSignedIn | Should Be $false
    }
    It 'rejects new login to an external or default home without starting a process' {
        $login = New-TestInstance 'CodexProfileSwitcher.CodexLogin' @($script:runner)
        $script:p.IsExternalHome = $true
        { $login.Start('codex.exe', $script:p) } | Should Throw
        $script:p.IsExternalHome = $false
        $script:p.CodeXHome = Join-Path $env:USERPROFILE '.codex'
        { $login.Start('codex.exe', $script:p) } | Should Throw
        $previous = $env:CODEX_HOME
        try {
            $env:CODEX_HOME = Join-Path $TestDrive 'current-default'
            $script:p.CodeXHome = $env:CODEX_HOME
            { $login.Start('codex.exe', $script:p) } | Should Throw
        } finally { $env:CODEX_HOME = $previous }
        $script:runner.LoginInfo | Should Be $null
    }
    It 'can check an existing external home without creating or relogging it' {
        $login = New-TestInstance 'CodexProfileSwitcher.CodexLogin' @($script:runner)
        $script:p.IsExternalHome = $true
        $script:p.CodeXHome = Join-Path $TestDrive 'external-existing'
        $login.CheckStatus('codex.exe', $script:p).IsSignedIn | Should Be $true
        (Test-Path -LiteralPath $script:p.CodeXHome) | Should Be $false
        $script:runner.LoginInfo | Should Be $null
    }
}
