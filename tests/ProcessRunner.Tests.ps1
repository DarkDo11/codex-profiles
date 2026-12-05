. (Join-Path $PSScriptRoot 'TestBootstrap.ps1')

Describe 'ProcessRunner' {
    It 'captures process output and error and returns the exit code' {
        $runner = New-TestInstance 'CodexProfileSwitcher.ProcessRunner' @()
        $arguments = '/d /c echo runner-out & echo runner-err 1>&2 & exit /b 9'
        $startInfo = New-Object System.Diagnostics.ProcessStartInfo -ArgumentList @($env:ComSpec, $arguments)
        $startInfo.CreateNoWindow = $true

        $result = $runner.Run($startInfo)

        $result.ExitCode | Should Be 9
        $result.StandardOutput.Trim() | Should Be 'runner-out'
        $result.StandardError.Trim() | Should Be 'runner-err'
        $result.Canceled | Should Be $false
    }

    It 'starts a process and returns its process handle' {
        $runner = New-TestInstance 'CodexProfileSwitcher.ProcessRunner' @()
        $startInfo = New-Object System.Diagnostics.ProcessStartInfo -ArgumentList @($env:ComSpec, '/d /c exit /b 3')
        $startInfo.CreateNoWindow = $true
        $process = $runner.Start($startInfo)
        try {
            $process | Should Not BeNullOrEmpty
            $process.WaitForExit()
            $process.ExitCode | Should Be 3
        }
        finally {
            if ($process) { $process.Dispose() }
        }
    }
}
