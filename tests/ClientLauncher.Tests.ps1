. (Join-Path $PSScriptRoot 'TestBootstrap.ps1')
if ((Get-TestType 'CodexProfileSwitcher.ClientLauncher') -and -not (Get-TestType 'LauncherBoundaryStub')) {
Add-Type -ReferencedAssemblies @((Get-TestType 'CodexProfileSwitcher.Profile').Assembly.Location, 'System.dll') -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using CodexProfileSwitcher;
public sealed class LauncherBoundaryStub : IUserEnvironmentStore, IEnvironmentNotifier, IProcessRunner, IClientDiscovery, IVsCodeExtensionRestarter {
 public string Value = "previous-home";
 public bool FailWrite, FailNotify, Missing, FailStart;
 public int Notifications, Starts, FailNotifyOnCall;
 public string BlockSelectionPath;
 public ProcessStartInfo Info;
 public int Restarts; public bool FailRestart; public string RestartHome, RestartRoot;
 public Task<LaunchResult> RestartAsync(Profile profile,string executable,string root) {
  Restarts++; RestartHome=profile.CodeXHome; RestartRoot=root;
  if(FailRestart) throw new Exception("sensitive");
  return Task.FromResult(new LaunchResult { Client=ClientKind.VisualStudioCode, Success=true, Message="fixture restarted" });
 }
 public string Get(string name) { return Value; }
 public void Set(string name, string value) { if (FailWrite) throw new Exception("sensitive"); Value = value; }
 public void NotifyEnvironmentChanged() {
  Notifications++;
  if (FailNotify || Notifications == FailNotifyOnCall) { FailNotify = false; throw new Exception("sensitive"); }
  if (BlockSelectionPath != null) System.IO.Directory.CreateDirectory(BlockSelectionPath);
 }
 public ClientAvailability FindClient(ClientKind kind) { return new ClientAvailability { Client = kind, IsAvailable = !Missing, ExecutablePath = @"C:\Program Files\test & client\client.exe", Message = "Not installed" }; }
 public Process Start(ProcessStartInfo info) {
  Starts++; Info = info;
  if (FailStart) throw new Exception("sensitive");
  return Process.GetCurrentProcess();
 }
 public ProcessResult Run(ProcessStartInfo info) { throw new NotSupportedException(); }
}
'@
}
Describe 'ClientLauncher' {
 BeforeEach {
  (Get-TestType 'CodexProfileSwitcher.ClientLauncher') | Should Not Be $null
  $script:storeRoot = Join-Path $TestDrive ([Guid]::NewGuid().ToString('N'))
  $script:store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:storeRoot)
  $script:p = New-TestProfile -CodeXHomePath (Join-Path $TestDrive 'account & home')
  $script:store.Add($script:p)
  $script:boundary = New-Object LauncherBoundaryStub
  $script:launcher = New-TestInstance 'CodexProfileSwitcher.ClientLauncher' @($script:store,$script:boundary,$script:boundary,$script:boundary,$script:boundary,$script:boundary)
 }
 It 'persists user home and selection and broadcasts activation' {
  $script:launcher.Activate($script:p).Success | Should Be $true
  $script:store.GetActiveProfileId() | Should Be $script:p.Id
  $script:boundary.Value | Should Be $script:p.CodeXHome
  $script:boundary.Notifications | Should Be 1
 }
 It 'restores environment and selection when notification fails' {
  $old = New-TestProfile -CodeXHomePath (Join-Path $TestDrive 'old-account')
  $script:store.Add($old); $script:store.SetActiveProfileId($old.Id)
  $script:boundary.FailNotify = $true
  $result = $script:launcher.Activate($script:p)
  $result.Success | Should Be $false
  $result.Message | Should Not Match 'sensitive'
  $script:store.GetActiveProfileId() | Should Be $old.Id
  $script:boundary.Value | Should Be 'previous-home'
 }
 It 'leaves selection unchanged when environment cannot be written' {
  $script:boundary.FailWrite = $true
  $script:launcher.Activate($script:p).Success | Should Be $false
  $script:store.GetActiveProfileId() | Should Be $null
 }
 It 'reports incomplete recovery when selection save and rollback broadcast fail' {
  # After the first successful broadcast, block the atomic active-selection write.
  $script:boundary.BlockSelectionPath = Join-Path $script:storeRoot 'active-profile'
  $script:boundary.FailNotifyOnCall = 2
  $result = $script:launcher.Activate($script:p)
  $result.Success | Should Be $false
  $script:boundary.Notifications | Should Be 2
  $script:boundary.Value | Should Be 'previous-home'
  $script:store.GetActiveProfileId() | Should Be $null
  $result.Message | Should Not Match 'were retained|sensitive'
  $result.Message | Should Match 'reactivate|retry'
  $result.Message | Should Match 'reopen|restart'
 }
 It 'rejects a caller home that disagrees with stored profile' {
  $script:p.CodeXHome = Join-Path $TestDrive 'imposter'
  $script:launcher.Activate($script:p).Success | Should Be $false
  { $script:launcher.CreateStartInfo($script:p,'client.exe','') } | Should Throw
  $script:boundary.Value | Should Be 'previous-home'
 }
 It 'isolates child home and clears inherited authentication overrides' {
  $names = @('OPENAI_API_KEY','CODEX_API_KEY','CODEX_ACCESS_TOKEN','OPENAI_BASE_URL')
  $previous = @{}
  try {
   foreach ($name in $names) { $previous[$name] = [Environment]::GetEnvironmentVariable($name); [Environment]::SetEnvironmentVariable($name,'competing-value') }
   $info = $script:launcher.CreateStartInfo($script:p,'C:\Program Files\client & tools\client.exe','--help')
   $info.EnvironmentVariables['CODEX_HOME'] | Should Be $script:p.CodeXHome
   foreach ($name in $names) { $info.EnvironmentVariables.ContainsKey($name) | Should Be $false }
   $info.FileName | Should Be 'C:\Program Files\client & tools\client.exe'
   $info.Arguments | Should Be '--help'
   $info.UseShellExecute | Should Be $false
  } finally { foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name,$previous[$name]) } }
 }
 It 'reports missing clients without starting processes' {
  $script:boundary.Missing = $true
  $script:launcher.Launch($script:p,'CodexCli').Success | Should Be $false
  $script:boundary.Starts | Should Be 0
 }
 It 'opens VS Code with the installed extensions and a distinct editor data directory for each profile' {
  $script:launcher.Launch($script:p,'VisualStudioCode').Success | Should Be $true
  $firstArguments = $script:boundary.Info.Arguments
  $firstArguments | Should Match '--user-data-dir "[^"]+" --extensions-dir "[^"]+"'
  $firstArguments | Should Match '^--new-window '
  $script:boundary.Info.EnvironmentVariables['CODEX_HOME'] | Should Be $script:p.CodeXHome
  $profile2 = New-TestProfile -CodeXHomePath (Join-Path $TestDrive 'second home')
  $script:store.Add($profile2)
  $script:launcher.Launch($profile2,'VisualStudioCode').Success | Should Be $true
  $script:boundary.Info.Arguments | Should Not Be $firstArguments
  $script:boundary.Info.EnvironmentVariables['CODEX_HOME'] | Should Be $profile2.CodeXHome
  $script:launcher.Launch($script:p,'VisualStudioCode').Success | Should Be $true
  $script:boundary.Info.Arguments | Should Be $firstArguments
 }
 It 'starts visible Codex CLI with the selected profile for history' {
  $script:launcher.Launch($script:p,'CodexCli').Success | Should Be $true
  $script:boundary.Info.CreateNoWindow | Should Be $false
  $script:boundary.Info.EnvironmentVariables['CODEX_HOME'] | Should Be $script:p.CodeXHome
  $script:boundary.Info.RedirectStandardOutput | Should Be $false
 }
 It 'runs the extension restart for the registered profile without launching or closing an editor' {
  $result = $script:launcher.RestartCodex($script:p)
  $result.Success | Should Be $true
  $result.RequiresReopen | Should Be $false
  $script:boundary.Restarts | Should Be 1
  $script:boundary.RestartHome | Should Be $script:p.CodeXHome
  $script:boundary.RestartRoot | Should Be $script:storeRoot
  $script:boundary.Value | Should Be 'previous-home'
  $script:boundary.Starts | Should Be 0
 }
 It 'does not send a restart when VS Code is unavailable or the caller home is changed' {
  $script:boundary.Missing=$true
  $script:launcher.RestartCodex($script:p).Success | Should Be $false
  $script:boundary.Restarts | Should Be 0
  $script:boundary.Missing=$false
  $script:p.CodeXHome=Join-Path $TestDrive 'imposter'
  $script:launcher.RestartCodex($script:p).Success | Should Be $false
  $script:boundary.Restarts | Should Be 0
 }
 It 'reports a restart failure without claiming success or exposing process errors' {
  $script:boundary.FailRestart=$true
  $result=$script:launcher.RestartCodex($script:p)
  $result.Success | Should Be $false
  $result.Message | Should Not Match 'sensitive'
 }
 It 'resumes a selected chat in CLI with the saved working directory and selected home' {
  $id = [Guid]::NewGuid().ToString()
  $work = (New-Item -ItemType Directory -Path (Join-Path $TestDrive 'workspace & files')).FullName
  $script:launcher.LaunchHistory($script:p,'CodexCli',$id,$work).Success | Should Be $true
  $script:boundary.Info.Arguments | Should Be ('resume ' + $id)
  $script:boundary.Info.WorkingDirectory | Should Be $work
  $script:boundary.Info.EnvironmentVariables['CODEX_HOME'] | Should Be $script:p.CodeXHome
 }
 It 'routes a selected chat URI to the selected VS Code instance and validates the thread ID' {
  $id = [Guid]::NewGuid().ToString()
  $script:launcher.LaunchHistory($script:p,'VisualStudioCode',$id,$null).Success | Should Be $true
  $script:boundary.Info.Arguments | Should Match ('--open-url "vscode://openai.chatgpt/local/' + $id + '"$')
  $script:boundary.Info.Arguments | Should Match '--user-data-dir "[^"]+"'
  $script:boundary.Info.Arguments | Should Match '^--reuse-window '
  $script:boundary.Info.EnvironmentVariables['CODEX_HOME'] | Should Be $script:p.CodeXHome
  $script:launcher.LaunchHistory($script:p,'VisualStudioCode','--new-window',$null).Success | Should Be $false
  $unsupported = [Enum]::ToObject((Get-TestType 'CodexProfileSwitcher.ClientKind'),42)
  $script:launcher.LaunchHistory($script:p,$unsupported,$id,$null).Success | Should Be $false
  $script:boundary.Starts | Should Be 1
 }
 It 'returns safe failures without leaking process errors' {
  $script:boundary.FailStart = $true
  $result = $script:launcher.Launch($script:p,'CodexCli')
  $result.Success | Should Be $false
  $result.Message | Should Not Match 'sensitive'
 }
 It 'refuses unsupported clients before discovery or starting a process' {
  $unsupported = [Enum]::ToObject((Get-TestType 'CodexProfileSwitcher.ClientKind'),42)
  $script:launcher.Launch($script:p,$unsupported).Success | Should Be $false
  $script:boundary.Starts | Should Be 0
  $discovery = New-TestInstance 'CodexProfileSwitcher.WindowsClientDiscovery' @()
  $result = $discovery.FindClient($unsupported)
  $result.IsAvailable | Should Be $false
  [string]::IsNullOrWhiteSpace($result.Message) | Should Be $false
 }
}
