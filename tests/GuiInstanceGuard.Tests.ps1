. (Join-Path $PSScriptRoot 'TestBootstrap.ps1')

Describe 'Per-user GUI instance lock' {
 It 'excludes a separate process then releases the Windows mutex' {
  $guardType = Get-TestType 'CodexProfileSwitcher.GuiInstanceGuard'
  $guardType | Should Not Be $null
  $fixtureSource = Join-Path $TestDrive 'MutexProbe.cs'
  $fixtureExe = Join-Path $TestDrive 'MutexProbe.exe'
  [IO.File]::WriteAllText($fixtureSource, @'
using CodexProfileSwitcher;
public static class MutexProbe {
 public static int Main() {
  using (GuiInstanceGuard guard = GuiInstanceGuard.TryAcquire()) { return guard == null ? 23 : 0; }
 }
}
'@)
  $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
  if (-not (Test-Path -LiteralPath $compiler)) { $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
  & $compiler /nologo /target:exe ('/out:' + $fixtureExe) (Join-Path $script:ProductionSourceRoot 'GuiInstanceGuard.cs') $fixtureSource
  $LASTEXITCODE | Should Be 0
  $guard = $guardType::TryAcquire()
  try {
   $guard | Should Not Be $null
   $runner = New-TestInstance 'CodexProfileSwitcher.ProcessRunner' @()
   $probeInfo = New-Object Diagnostics.ProcessStartInfo -ArgumentList @($fixtureExe)
   $runner.Run($probeInfo).ExitCode | Should Be 23
  } finally { if ($guard) { $guard.Dispose() } }
  $probeInfo = New-Object Diagnostics.ProcessStartInfo -ArgumentList @($fixtureExe)
  $runner.Run($probeInfo).ExitCode | Should Be 0
 }
}
