Describe 'VS Code extension restart bridge' {
    It 'confirms host replacement and Codex activation while isolating requests by window and home' {
        $codePath=Join-Path $env:LOCALAPPDATA 'Programs\Microsoft VS Code\Code.exe'
        if(-not (Test-Path -LiteralPath $codePath)) {
            Set-TestInconclusive -Message 'VS Code supplies the Node runtime for the bridge tests.'
            return
        }
        $info=New-Object Diagnostics.ProcessStartInfo
        $info.FileName=$codePath
        $info.Arguments='--test "' + (Join-Path $PSScriptRoot 'fixtures\VsCodeBridge.test.cjs') + '"'
        $info.UseShellExecute=$false
        $info.CreateNoWindow=$true
        $info.RedirectStandardOutput=$true
        $info.RedirectStandardError=$true
        $info.EnvironmentVariables['ELECTRON_RUN_AS_NODE']='1'
        $process=New-Object Diagnostics.Process
        $process.StartInfo=$info
        try {
            [void]$process.Start()
            $output=$process.StandardOutput.ReadToEndAsync()
            $errorOutput=$process.StandardError.ReadToEndAsync()
            $process.WaitForExit()
            if($process.ExitCode){throw ($output.Result + $errorOutput.Result)}
            $process.ExitCode | Should Be 0
        } finally {$process.Dispose()}
    }
}
