. (Join-Path $PSScriptRoot 'TestBootstrap.ps1')
. (Join-Path $PSScriptRoot 'SubscriptionTestTools.ps1')
if ((Get-TestType 'CodexProfileSwitcher.ProfileWorkflow') -and -not (Get-TestType 'UiBoundary')) {
Add-Type -ReferencedAssemblies @((Get-TestType 'CodexProfileSwitcher.Profile').Assembly.Location, 'System.dll', 'System.Windows.Forms.dll') -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using CodexProfileSwitcher;
public sealed class UiBoundary : IUserEnvironmentStore, IEnvironmentNotifier, IProcessRunner, IClientDiscovery, IUserDialogs, IVsCodeExtensionRestarter {
 public string Value = "untouched", Message; public bool Confirmed, Running, Missing; public int Starts, Writes, LoginCode, StatusCode = 1;
 public string ClientPath = @"C:\fake\codex.exe", LaunchedHome, LaunchArguments;
 public int Restarts; public string RestartHome;
 public Task<LaunchResult> RestartAsync(Profile profile,string executable,string root) {
  Restarts++; RestartHome=profile.CodeXHome;
  return Task.FromResult(new LaunchResult {Client=ClientKind.VisualStudioCode,Success=true,Message="fixture restarted"});
 }
 public ProfileStore ActivateDuringConfirm; public string ConfirmProfileId;
 public string Get(string name) { return Value; }
 public void Set(string name,string value) { Writes++; Value = value; }
 public void NotifyEnvironmentChanged() { }
 public bool Confirm(string text) { Message = text; if (ActivateDuringConfirm != null) ActivateDuringConfirm.SetActiveProfileId(ConfirmProfileId); return Confirmed; }
 public void ShowMessage(string text) { Message = text; }
 public ClientAvailability FindClient(ClientKind kind) { return new ClientAvailability { Client = kind, IsAvailable = !Missing, ExecutablePath = ClientPath }; }
 public bool IsRunning(ClientKind kind) { return Running; }
 public Process Start(ProcessStartInfo info) { Starts++; LaunchedHome = info.EnvironmentVariables["CODEX_HOME"]; LaunchArguments = info.Arguments; var p = new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec"), "/d /c exit /b " + LoginCode) { UseShellExecute = false, CreateNoWindow = true }; return Process.Start(p); }
 public ProcessResult Run(ProcessStartInfo info) { return new ProcessResult { ExitCode = StatusCode }; }
 [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
 public static void ScrollDown(ListBox list) { SendMessage(list.Handle, 0x020A, new IntPtr(-120 << 16), IntPtr.Zero); }
}
'@
}
Describe 'Desktop profile workflows' {
 BeforeEach {
  (Get-TestType 'CodexProfileSwitcher.ProfileWorkflow') | Should Not Be $null
  $script:root = Join-Path $TestDrive ([Guid]::NewGuid().ToString('N'))
  $script:store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:root)
  $script:secrets = New-TestInstance 'CodexProfileSwitcher.SecretStore' @($script:root)
  $script:writer = New-TestInstance 'CodexProfileSwitcher.CodexConfigWriter' @()
  $script:boundary = New-Object UiBoundary
  $script:login = New-TestInstance 'CodexProfileSwitcher.CodexLogin' @($script:boundary)
  $script:launcher = New-TestInstance 'CodexProfileSwitcher.ClientLauncher' @($script:store,$script:boundary,$script:boundary,$script:boundary,$script:boundary,$script:boundary)
  $script:flow = New-TestInstance 'CodexProfileSwitcher.ProfileWorkflow' @($script:store,$script:secrets,$script:writer,$script:login,$script:launcher,$script:boundary)
 }
 function New-ApiInput([string]$url = 'https://example.com/v1') {
  $input = New-TestInstance 'CodexProfileSwitcher.ApiProfileInput' @()
  $input.Name = 'Рабочий API'; $input.Provider = 'Провайдер'; $input.BaseUrl = $url; $input.Model = 'model'; $input.ApiKey = 'never-display-key'
  return $input
 }
 It 'creates unique isolated API homes with stable installed helper and no key in metadata or config' {
  $p = $script:flow.AddApi((New-ApiInput))
  $script:secrets.Read($p.Id) | Should Be 'never-display-key'
  $config = Get-Content (Join-Path $p.CodeXHome 'config.toml') -Raw
  $config | Should Match 'app\\\\CodexProfileSwitcher.exe'
  $config | Should Not Match 'never-display-key'
  (Get-Content (Join-Path $script:root 'profiles.xml') -Raw) | Should Not Match 'never-display-key'
  $script:flow.AddApi((New-ApiInput)).CodeXHome | Should Not Be $p.CodeXHome
  $script:boundary.Writes | Should Be 0
 }
 It 'rejects unsafe and incomplete API endpoints before creating files' {
  foreach ($url in @('relative','ftp://example.com','http://example.com','https://user:pass@example.com','https://example.com?key=abc','https://example.com/#key')) {
   { $script:flow.AddApi((New-ApiInput $url)) } | Should Throw
  }
  $i = New-ApiInput; $i.Model = ''; { $script:flow.AddApi($i) } | Should Throw
  $i = New-ApiInput; $i.ApiKey = ''; { $script:flow.AddApi($i) } | Should Throw
  $script:store.Load().Count | Should Be 0
 }
 It 'allows HTTP only on loopback addresses' {
  foreach ($url in @('http://localhost:1234/v1','http://127.0.0.1:1234/v1','http://[::1]:1234/v1')) { $script:flow.AddApi((New-ApiInput $url)).Id | Should Not BeNullOrEmpty }
 }
 It 'keeps removed API authentication usable until explicit full deletion' {
  $p = $script:flow.AddApi((New-ApiInput))
  $homeBefore = Get-TestHomeFingerprint $p.CodeXHome
  $cipherPath = Join-Path $script:root ('secrets\' + $p.Id + '.bin')
  $cipherBefore = (Get-FileHash -LiteralPath $cipherPath).Hash
  $script:flow.Remove($p.Id,$false) | Should Be $true
  $script:store.Load().Count | Should Be 0
  $script:flow.Profiles.Count | Should Be 0
  (Get-TestHomeFingerprint $p.CodeXHome) | Should Be $homeBefore
  (Get-FileHash -LiteralPath $cipherPath).Hash | Should Be $cipherBefore
  $token = Get-TestType 'CodexProfileSwitcher.TokenCommand'
  $out = New-Object IO.StringWriter; $err = New-Object IO.StringWriter
  $token::Run($p.Id,$script:secrets,$out,$err) | Should Be 0
  $out.ToString() | Should Be 'never-display-key'
  $err.ToString() | Should Be ''
  $script:flow.Remove($p.Id,$true) | Should Be $false
  (Test-Path $p.CodeXHome) | Should Be $true
  $script:boundary.Confirmed = $true
  $script:flow.Remove($p.Id,$true) | Should Be $true
  (Test-Path $p.CodeXHome) | Should Be $false
  (Test-Path $cipherPath) | Should Be $false
  $out = New-Object IO.StringWriter; $err = New-Object IO.StringWriter
  $token::Run($p.Id,$script:secrets,$out,$err) | Should Be 1
  $out.ToString() | Should Be ''
  (Get-Content (Join-Path $script:root 'profiles.xml') -Raw) | Should Not Match $p.Id
  # Even a leftover/reintroduced ciphertext must not authorize a forgotten ID.
  $script:secrets.Save($p.Id,'orphan-after-delete')
  $out = New-Object IO.StringWriter; $err = New-Object IO.StringWriter
  $token::Run($p.Id,$script:secrets,$out,$err) | Should Be 1
  $out.ToString() | Should Be ''
 }
 It 'preserves retained credentials through visible Save rename and add without accepting retained identity collisions' {
  $retained = $script:flow.AddApi((New-ApiInput)); $script:flow.Remove($retained.Id,$false) | Should Be $true
  $visible = $script:flow.AddApi((New-ApiInput))
  $script:flow.Rename($visible.Id,'Renamed')
  $script:store.Save($script:store.Load())
  { $script:store.Add($retained) } | Should Throw
  { $script:store.Save((New-TestProfileList @($visible,$retained))) } | Should Throw
  $collision = New-TestProfile -CodeXHomePath $retained.CodeXHome
  { $script:store.Add($collision) } | Should Throw
  $script:store.Load().Count | Should Be 1
  $token = Get-TestType 'CodexProfileSwitcher.TokenCommand'
  $out = New-Object IO.StringWriter; $err = New-Object IO.StringWriter
  $token::Run($retained.Id,$script:secrets,$out,$err) | Should Be 0
  $out.ToString() | Should Be 'never-display-key'
 }
 It 'retains an API registration omitted by public Save' {
  $p = $script:flow.AddApi((New-ApiInput))
  $empty = $script:store.Load(); $empty.Clear(); $script:store.Save($empty)
  $script:store.Load().Count | Should Be 0
  $token = Get-TestType 'CodexProfileSwitcher.TokenCommand'
  $out = New-Object IO.StringWriter; $err = New-Object IO.StringWriter
  $token::Run($p.Id,$script:secrets,$out,$err) | Should Be 0
  $out.ToString() | Should Be 'never-display-key'
 }
 It 'keeps retained external homes protected from explicit deletion' {
  $existingHome = Join-Path $script:root 'external'; [void][IO.Directory]::CreateDirectory($existingHome)
  $script:boundary.StatusCode = 0
  $p = $script:flow.RegisterExisting('Existing',$existingHome)
  $script:flow.Remove($p.Id,$false) | Should Be $true
  $script:boundary.Confirmed = $true
  $message = ''
  try { $script:flow.Remove($p.Id,$true) } catch { $message = $_.Exception.ToString() }
  $message | Should Match 'Внешняя папка'
  (Test-Path $existingHome) | Should Be $true
 }
 It 'requires explicit confirmation before deleting files and keys' {
  $p = $script:flow.AddApi((New-ApiInput))
  $script:flow.Remove($p.Id,$true) | Should Be $false
  $script:store.Load().Count | Should Be 1
  (Test-Path $p.CodeXHome) | Should Be $true
  $script:boundary.Confirmed = $true
  $script:flow.Remove($p.Id,$true) | Should Be $true
  (Test-Path $p.CodeXHome) | Should Be $false
  $script:secrets.Read($p.Id) | Should Be $null
 }
 It 'blocks removing active profile even when deletion is confirmed' {
  $p = $script:flow.AddApi((New-ApiInput)); $script:store.SetActiveProfileId($p.Id); $script:boundary.Confirmed = $true
  { $script:flow.Remove($p.Id,$false) } | Should Throw
  { $script:flow.Remove($p.Id,$true) } | Should Throw
  $script:store.GetActiveProfileId() | Should Be $p.Id
 }
 It 'preserves home key and metadata when profile becomes active during delete confirmation' {
  $p = $script:flow.AddApi((New-ApiInput))
  $script:boundary.Confirmed = $true
  $script:boundary.ActivateDuringConfirm = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:root)
  $script:boundary.ConfirmProfileId = $p.Id
  { $script:flow.Remove($p.Id,$true) } | Should Throw
  (Test-Path (Join-Path $p.CodeXHome 'config.toml')) | Should Be $true
  $script:secrets.Read($p.Id) | Should Be 'never-display-key'
  $script:store.Load().Count | Should Be 1
  $script:store.GetActiveProfileId() | Should Be $p.Id
 }
 It 'refuses active home deletion at the store boundary without removing metadata or key' {
  $p = $script:flow.AddApi((New-ApiInput)); $script:store.SetActiveProfileId($p.Id)
  { $script:store.DeleteManagedProfileData($p.Id) } | Should Throw
  (Test-Path (Join-Path $p.CodeXHome 'config.toml')) | Should Be $true
  $script:secrets.Read($p.Id) | Should Be 'never-display-key'
  $script:store.Load().Count | Should Be 1
 }
 It 'registers existing home after status check and rejects external data deletion' {
  $existingHome = Join-Path $script:root 'external'; [void][IO.Directory]::CreateDirectory($existingHome)
  $script:flow.RegisterExisting('Существующий',$existingHome) | Should Be $null
  $script:boundary.StatusCode = 0
  $p = $script:flow.RegisterExisting('Существующий',$existingHome)
  $p.IsExternalHome | Should Be $true
  $script:boundary.Confirmed = $true
  { $script:flow.Remove($p.Id,$true) } | Should Throw
  (Test-Path $existingHome) | Should Be $true
 }
 It 'keeps failed or canceled login profiles inactive and permits retry' {
  $p = $script:flow.AddAccount('Личный')
  foreach ($code in @(1,-1073741510,0)) {
   $script:boundary.LoginCode = $code
   $script:flow.LoginAsync($p.Id).GetAwaiter().GetResult() | Should Be $false
   $script:store.GetActiveProfileId() | Should Be $null
  }
  $script:boundary.StatusCode = 0
  $script:flow.LoginAsync($p.Id).GetAwaiter().GetResult() | Should Be $true
  $script:store.GetActiveProfileId() | Should Be $null
 }
 It 'never overwrites a signed-in home when retrying login' {
  $p = $script:flow.AddAccount('Личный'); $script:boundary.StatusCode = 0
  $script:flow.LoginAsync($p.Id).GetAwaiter().GetResult() | Should Be $true
  $script:boundary.Starts | Should Be 0
 }
 It 'verifies account status before activation and writes only on explicit successful activate' {
  $p = $script:flow.AddAccount('Личный')
  $script:flow.ActivateAsync($p.Id).GetAwaiter().GetResult() | Should Be $false
  $script:boundary.Writes | Should Be 0
  $script:boundary.StatusCode = 0
  $script:flow.ActivateAsync($p.Id).GetAwaiter().GetResult() | Should Be $true
  $script:boundary.Writes | Should Be 1
  $script:boundary.Message | Should Match 'Windows|WSL'
  $script:flow.ActivateAsync($p.Id).GetAwaiter().GetResult() | Should Be $true
  $script:boundary.Writes | Should Be 2
  $script:boundary.Value | Should Be $p.CodeXHome
 }
 It 'keeps chat history files in the previous profile when another profile is activated' {
   $first = $script:flow.AddApi((New-ApiInput))
   $second = $script:flow.AddApi((New-ApiInput))
   $historyPath = Join-Path $first.CodeXHome 'sessions\2026\12\05\chat.jsonl'
   [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($historyPath))
   [IO.File]::WriteAllText($historyPath, '{"chat":"keep"}')
   $script:store.SetActiveProfileId($first.Id)
   $script:flow.ActivateAsync($second.Id).GetAwaiter().GetResult() | Should Be $true
   (Test-Path -LiteralPath $historyPath) | Should Be $true
   (Get-Content -LiteralPath $historyPath -Raw) | Should Be '{"chat":"keep"}'
  }
 It 'shows unavailable client guidance and allows profile-specific VS Code alongside another editor' {
  $p = $script:flow.AddApi((New-ApiInput)); $script:boundary.Missing = $true
  $script:flow.Launch($p.Id,'CodexCli') | Should Be $false
  $script:boundary.Message | Should Match 'недоступ|установ'
  $script:boundary.Missing = $false; $script:boundary.Running = $true
  $script:flow.Launch($p.Id,'VisualStudioCode') | Should Be $true
  $script:boundary.Starts | Should Be 1
 }
 It 'renames only metadata and keeps identity home and key' {
  $p = $script:flow.AddApi((New-ApiInput)); $script:flow.Rename($p.Id,'Новое имя')
  $script:store.Load()[0].Name | Should Be 'Новое имя'
  $script:store.Load()[0].CodeXHome | Should Be $p.CodeXHome
  $script:secrets.Read($p.Id) | Should Be 'never-display-key'
 }
 It 'renders selected active profile details without exposing key and starts without environment writes' {
  $p = $script:flow.AddApi((New-ApiInput)); $script:store.SetActiveProfileId($p.Id)
  $form = New-TestInstance 'CodexProfileSwitcher.MainForm' @($script:store,$script:secrets,$script:writer,$script:login,$script:launcher,$script:boundary)
  try {
   $form.Controls.Find('ProfileList',$true)[0].Items.Count | Should Be 1
   $form.Controls.Find('ProfileTitle',$true)[0].Text | Should Be $p.Name
   $form.Controls.Find('ActiveBadge',$true)[0].Text | Should Match 'Активный'
   $form.Controls.Find('ProfileDetails',$true)[0].Text | Should Not Match 'never-display-key'
   $script:boundary.Writes | Should Be 0
  } finally { $form.Dispose() }
 }
 It 'opens the selected profile directly in native VS Code without switching sections or changing the active Windows profile' {
  $active = $script:flow.AddApi((New-ApiInput))
  $chosen = $script:flow.AddAccount('Selected account')
  $script:store.SetActiveProfileId($active.Id)
  $form = New-TestInstance 'CodexProfileSwitcher.MainForm' @($script:store,$script:secrets,$script:writer,$script:login,$script:launcher,$script:boundary)
  try {
   $form.Controls.Find('GeneralMode',$true).Count | Should Be 0
   $form.Controls.Find('CodexMode',$true).Count | Should Be 0
   $form.Controls.Find('ClientChoice',$true).Count | Should Be 0
   $form.Controls.Find('ProfileList',$true)[0].SelectedIndex = 1
   $open = $form.Controls.Find('OpenNativeCodex',$true)[0]
   $open.Parent.Name | Should Be 'ProfileActions'
   $open.Text | Should Be 'Открыть отдельное окно VS Code с профилем'
   $form.Controls.Find('OpenCodexHistory',$true)[0].Parent.Name | Should Be 'ProfileActions'
   $click = $open.GetType().GetMethod('OnClick',[Reflection.BindingFlags]'Instance,NonPublic')
   $script:boundary.Starts | Should Be 0
   [void]$click.Invoke($open,@([EventArgs]::Empty))
   $script:boundary.Starts | Should Be 1
   $script:boundary.LaunchedHome | Should Be $chosen.CodeXHome
   $script:boundary.LaunchArguments | Should Match ('--user-data-dir .*' + [Guid]::Parse($chosen.Id).ToString('N'))
   $script:boundary.LaunchArguments | Should Match '^--new-window '
   $script:store.GetActiveProfileId() | Should Be $active.Id
   $script:boundary.Writes | Should Be 0
  } finally { $form.Dispose() }
 }
 It 'allows reapplying the marked-active profile from the recovery button while keeping removal blocked' {
  $p = $script:flow.AddApi((New-ApiInput)); $script:store.SetActiveProfileId($p.Id)
  $form = New-TestInstance 'CodexProfileSwitcher.MainForm' @($script:store,$script:secrets,$script:writer,$script:login,$script:launcher,$script:boundary)
  try {
   $flags = [Reflection.BindingFlags]'Instance,NonPublic'
   $button = $form.GetType().GetField('activate',$flags).GetValue($form)
   $button.Enabled | Should Be $true
   $button.Text | Should Be 'Применить повторно'
   $form.GetType().GetField('remove',$flags).GetValue($form).Enabled | Should Be $false
   $form.GetType().GetField('delete',$flags).GetValue($form).Enabled | Should Be $false
  } finally { $form.Dispose() }
 }
 It 'masks and clears key in the real API save dialog' {
  $dialog = New-TestInstance 'CodexProfileSwitcher.ApiProfileDialog' @($script:flow,$script:boundary)
  try {
   foreach ($pair in @(@('ProfileName','API'),@('ProviderName','Provider'),@('BaseUrl','https://example.com/v1'),@('Model','model'),@('ApiKey','never-display-key'))) { $dialog.Controls.Find($pair[0],$true)[0].Text = $pair[1] }
   $key = $dialog.Controls.Find('ApiKey',$true)[0]
   $key.UseSystemPasswordChar | Should Be $true
   $dialog.TrySave() | Should Be $true
   $key.Text | Should Be ''
   $script:store.Load().Count | Should Be 1
  } finally { $dialog.Dispose() }
 }
 It 'edits an active API profile without changing its identity, home, history or blank key' {
  $p = $script:flow.AddApi((New-ApiInput))
  $script:store.SetActiveProfileId($p.Id)
  $config = Join-Path $p.CodeXHome 'config.toml'
  $text = [IO.File]::ReadAllText($config).Replace('model = "model"', "model  =  'manually-selected' # local setting")
  [IO.File]::WriteAllText($config, $text)
  Add-Content -LiteralPath $config -Value "`n[features]`nshell_snapshot = true"
  $history = Join-Path $p.CodeXHome 'history.jsonl'
  Set-Content -LiteralPath $history -Value 'existing conversation'
  $cipherPath = Join-Path $script:root ('secrets\' + $p.Id + '.bin')
  $cipherBefore = (Get-FileHash -LiteralPath $cipherPath).Hash
  $dialog = New-TestInstance 'CodexProfileSwitcher.ApiProfileDialog' @($script:flow,$script:boundary,$p,$true)
  try {
   $dialog.Controls.Find('ApiKey',$true)[0].Text | Should Be ''
   $dialog.Controls.Find('ProfileName',$true)[0].Text = 'Renamed API'
   $dialog.Controls.Find('Model',$true)[0].Text = 'switched-model'
   $dialog.TrySave() | Should Be $true
   $edited = $dialog.SavedProfile
  } finally { $dialog.Dispose() }
  $edited.Id | Should Be $p.Id
  $edited.CodeXHome | Should Be $p.CodeXHome
  $script:store.GetActiveProfileId() | Should Be $p.Id
  $script:store.Load()[0].Name | Should Be 'Renamed API'
  (Get-FileHash -LiteralPath $cipherPath).Hash | Should Be $cipherBefore
  (Get-Content -LiteralPath $history) | Should Be 'existing conversation'
  (Get-Content -LiteralPath $config -Raw) | Should Match 'model  =  "switched-model" # local setting'
  (Get-Content -LiteralPath $config -Raw) | Should Match 'shell_snapshot = true'
 }
 It 'replaces a key without exposing it and refuses an older helper after an endpoint change' {
  $p = $script:flow.AddApi((New-ApiInput))
  $input = New-ApiInput 'https://other.example.com/v1'
  $input.ApiKey = 'replacement-test-key'
  $edited = $script:flow.EditApi($p.Id,$input)
  $edited.RequiresBoundApiToken | Should Be $true
  $script:secrets.Read($edited.Id) | Should Be 'replacement-test-key'
  $config = Get-Content -LiteralPath (Join-Path $p.CodeXHome 'config.toml') -Raw
  $config | Should Match 'base_url = "https://other.example.com/v1"'
  $config | Should Not Match 'replacement-test-key'
  $binding = [regex]::Match($config,'args = \["token", "[^"]+", "([A-Z0-9]+)"\]').Groups[1].Value
  $binding | Should Not BeNullOrEmpty
  $token = Get-TestType 'CodexProfileSwitcher.TokenCommand'
  $out = New-Object IO.StringWriter; $err = New-Object IO.StringWriter
  $token::Run($p.Id,$script:secrets,$out,$err) | Should Be 1
  $out.ToString() | Should Be ''
  $out = New-Object IO.StringWriter; $err = New-Object IO.StringWriter
  $method = $token.GetMethods([Reflection.BindingFlags]'Static,NonPublic') | Where-Object Name -eq Run
  $method.Invoke($null,@($p.Id,$binding,$script:secrets.PSObject.BaseObject,$out.PSObject.BaseObject,$err.PSObject.BaseObject)) | Should Be 0
  $out.ToString() | Should Be 'replacement-test-key'
 }
 It 'restores a hidden API profile by the same ID while keeping its protected key' {
  $p = $script:flow.AddApi((New-ApiInput))
  $script:flow.Remove($p.Id,$false) | Should Be $true
  $script:flow.HiddenProfiles[0].Id | Should Be $p.Id
  $script:flow.Restore($p.Id)
  $script:flow.HiddenProfiles.Count | Should Be 0
  $script:flow.Profiles[0].Id | Should Be $p.Id
  $script:secrets.Read($p.Id) | Should Be 'never-display-key'
 }
 It 'completes an interrupted API edit before hiding the profile' {
  $p = $script:flow.AddApi((New-ApiInput))
  $journal = Join-Path $script:root 'pending-api-edit.xml'
  $editInput = New-ApiInput
  $editInput.ApiKey = 'retried-test-key'
  $editInput.Model = 'model-after-retry'
  $lock = [IO.File]::Open((Join-Path $p.CodeXHome 'config.toml'), 'Open', 'Read', 'Read')
  try { { $script:flow.EditApi($p.Id,$editInput) } | Should Throw }
  finally { $lock.Dispose() }
  (Test-Path -LiteralPath $journal) | Should Be $true
  (Get-Content -LiteralPath $journal -Raw) | Should Not Match 'retried-test-key'
  $script:flow.Remove($p.Id,$false) | Should Be $true
  (Test-Path -LiteralPath $journal) | Should Be $false
  $script:flow.HiddenProfiles[0].Model | Should Be 'model-after-retry'
  $script:secrets.Read($p.Id) | Should Be 'retried-test-key'
 }
 It 'scrolls a long profile list independently of the add buttons' {
  for ($i=1; $i -le 18; $i++) { [void]$script:flow.AddAccount("Account $i") }
  $form = New-TestInstance 'CodexProfileSwitcher.MainForm' @($script:store,$script:secrets,$script:writer,$script:login,$script:launcher,$script:boundary)
  try {
   $list = $form.Controls.Find('ProfileList',$true)[0]
   $add = $list.Parent.Controls | Where-Object Text -eq '+  Аккаунт ChatGPT'
   $list.Items.Count | Should Be 18
   $initialAddTop = $add.Top
   [UiBoundary]::ScrollDown($list)
   $list.TopIndex | Should BeGreaterThan 0
   $add.Top | Should Be $initialAddTop
   $add.Enabled | Should Be $true
  } finally { $form.Dispose() }
 }
 It 'restores the selected light palette in the next window' {
  $dependencies = @($script:store,$script:secrets,$script:writer,$script:login,$script:launcher,$script:boundary)
  $form = New-TestInstance 'CodexProfileSwitcher.MainForm' $dependencies
  try {
   $form.BackColor.GetBrightness() | Should BeLessThan 0.5
   $toggle = $form.GetType().GetMethod('ToggleTheme',[Reflection.BindingFlags]'Instance,NonPublic')
   [void]$toggle.Invoke($form,@())
   $form.BackColor.GetBrightness() | Should BeGreaterThan 0.5
  } finally { $form.Dispose() }
  $reopened = New-TestInstance 'CodexProfileSwitcher.MainForm' $dependencies
  try { $reopened.BackColor.GetBrightness() | Should BeGreaterThan 0.5 }
  finally { $reopened.Dispose() }
 }
 It 'consumes a reset only after confirmation and preserves the request ID across an uncertain reply' {
  $p = $script:flow.AddAccount('Reset test')
  [void][IO.Directory]::CreateDirectory($p.CodeXHome)
  $stub = Join-Path $script:root 'ResetTestServer.exe'
  $stubSource = Join-Path $script:root 'ResetTestServer.cs'
  [IO.File]::WriteAllText($stubSource, @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

public static class ResetTestServer {
 public static void Main() {
  var serializer = new JavaScriptSerializer();
  string requests = Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME"), "requests.txt");
  string line;
  while ((line = Console.ReadLine()) != null) {
   var message = serializer.Deserialize<Dictionary<string, object>>(line);
   if (!message.ContainsKey("id")) continue;
   object result = new { };
   if ((string)message["method"] == "account/rateLimitResetCredit/consume") {
    var parameters = (Dictionary<string, object>)message["params"];
    bool retry = File.Exists(requests);
    File.AppendAllText(requests, (string)parameters["idempotencyKey"] + Environment.NewLine);
    if (!retry) return;
    result = new { outcome = "alreadyRedeemed" };
  }
   Console.WriteLine(serializer.Serialize(new { id = message["id"], result = result }));
  }
 }
}
'@)
  $compilation = & $compiler /nologo /target:exe ('/out:' + $stub) /reference:System.Web.Extensions.dll $stubSource 2>&1
  if ($LASTEXITCODE) { throw ($compilation -join [Environment]::NewLine) }
  $script:boundary.ClientPath = $stub
  $requests = Join-Path $p.CodeXHome 'requests.txt'
  $journal = Join-Path $script:root ('limit-resets\' + [Guid]::Parse($p.Id).ToString('N') + '.txt')
  $script:flow.UseLimitResetAsync($p.Id,1).GetAwaiter().GetResult() | Should BeNullOrEmpty
  $script:boundary.Message | Should Match 'Вы уверены'
  (Test-Path -LiteralPath $requests) | Should Be $false
  (Test-Path -LiteralPath $journal) | Should Be $false
  $script:boundary.Confirmed = $true
  $script:flow.UseLimitResetAsync($p.Id,1).GetAwaiter().GetResult().ToString() | Should Be 'Unconfirmed'
  (Test-Path -LiteralPath $journal) | Should Be $true
  $script:flow.UseLimitResetAsync($p.Id,0).GetAwaiter().GetResult().ToString() | Should Be 'Reset'
  $ids = @(Get-Content -LiteralPath $requests)
  $ids.Count | Should Be 2
  $ids[1] | Should Be $ids[0]
  (Test-Path -LiteralPath $journal) | Should Be $false
 }
 It 'uses one history provider with only the selected API endpoint and key helper after editing' {
  $first=$script:flow.AddApi((New-ApiInput 'https://first.example.com/v1'))
  $second=$script:flow.AddApi((New-ApiInput 'https://second.example.com/v1'))
  $flags=[Reflection.BindingFlags]'Instance,NonPublic'
  $type=Get-TestType 'CodexProfileSwitcher.SharedHistory'
  $shared=[Activator]::CreateInstance($type,$flags,$null,@($script:store.PSObject.BaseObject),$null)
  [void]$type.GetMethod('Enable',$flags,$null,[Type[]]@(),$null).Invoke($shared,@())
  foreach($p in @($first,$second)) {
   $config=[IO.File]::ReadAllText((Join-Path $p.CodeXHome 'config.toml'))
   $config | Should Match 'model_provider = "cps"'
   $block=$config.Substring($config.IndexOf('# BEGIN CODEX PROFILES HISTORY'))
   $block | Should Match ([regex]::Escape($p.BaseUrl))
   $block | Should Match ([regex]::Escape($p.Id))
   $block | Should Not Match 'never-display-key'
  }
  $input=New-ApiInput 'https://edited.example.com/v1'
  $edited=$script:flow.EditApi($second.Id,$input)
  $config=[IO.File]::ReadAllText((Join-Path $edited.CodeXHome 'config.toml'))
  $block=$config.Substring($config.IndexOf('# BEGIN CODEX PROFILES HISTORY'))
  $block | Should Match 'https://edited.example.com/v1'
  $block | Should Not Match ([regex]::Escape($first.Id))
  $script:secrets.Read($edited.Id) | Should Be 'never-display-key'
 }
 It 'retains chat and attachment paths after deleting a profile with shared history' {
  $p=$script:flow.AddApi((New-ApiInput))
  $historyRoot=Join-Path $script:root 'history'
  [void][IO.Directory]::CreateDirectory($historyRoot)
  [IO.File]::WriteAllText((Join-Path $historyRoot 'enabled'),'1')
  $rollout=Join-Path $p.CodeXHome 'sessions\2026\12\05\fixture.jsonl'
  $attachment=Join-Path $p.CodeXHome 'attachments\fixture.txt'
  foreach($path in @($rollout,$attachment)) {
   [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
   [IO.File]::WriteAllText($path,'preserved fixture data')
  }
  $script:boundary.Confirmed=$true
  $script:flow.Remove($p.Id,$true) | Should Be $true
  foreach($path in @($rollout,$attachment)) { [IO.File]::ReadAllText($path) | Should Be 'preserved fixture data' }
  (Test-Path (Join-Path $p.CodeXHome 'config.toml')) | Should Be $false
  $script:secrets.Read($p.Id) | Should BeNullOrEmpty
  $script:flow.Profiles.Count | Should Be 0
 }
 It 'refreshes every visible and hidden account including cached subscriptions with the actual refresh button' {
  $first=$script:flow.AddAccount('First')
  $second=$script:flow.AddAccount('Second')
  $hidden=$script:flow.AddAccount('Hidden')
  $api=$script:flow.AddApi((New-ApiInput))
  $script:flow.Remove($hidden.Id,$false) | Should Be $true
  foreach($account in @($first,$second,$hidden)) {
   Write-SubscriptionTestAuth $account.CodeXHome -Plan 'pro_ultra'
   [IO.File]::WriteAllText((Join-Path $account.CodeXHome 'subscription-fixture.json'),'{"plan":"pro_ultra"}')
  }
  $script:boundary.ClientPath=New-SubscriptionTestServer $script:root
  $form=New-TestInstance 'CodexProfileSwitcher.MainForm' @($script:store,$script:secrets,$script:writer,$script:login,$script:launcher,$script:boundary)
  try {
   $flags=[Reflection.BindingFlags]'Instance,NonPublic'
   $seed=$form.GetType().GetMethod('RefreshLimits',$flags).Invoke($form,@($first.PSObject.BaseObject,$false))
   Wait-SubscriptionUiTask $seed
   $button=$form.Controls.Find('RefreshAllAccounts',$true)[0]
   $click=$button.GetType().GetMethod('OnClick',$flags)
   [void]$click.Invoke($button,@([EventArgs]::Empty))
   $busyField=$form.GetType().GetField('busy',$flags)
   $deadline=[DateTime]::UtcNow.AddSeconds(30)
   while(($busyField.GetValue($form) -or -not $button.Enabled) -and [DateTime]::UtcNow -lt $deadline) {
    [System.Windows.Forms.Application]::DoEvents()
    Start-Sleep -Milliseconds 10
   }
   $busyField.GetValue($form) | Should Be $false
   foreach($account in @($first,$second,$hidden)) {
    $requests=@(Get-Content -LiteralPath (Join-Path $account.CodeXHome 'subscription-requests.jsonl') | ForEach-Object { $_ | ConvertFrom-Json })
    $checks=@($requests | Where-Object method -eq 'account/read')
    $checks[-1].params.refreshToken | Should Be $true
    @($requests | Where-Object method -eq 'account/rateLimits/read').Count | Should BeGreaterThan 0
   }
   $firstRequests=@(Get-Content -LiteralPath (Join-Path $first.CodeXHome 'subscription-requests.jsonl') | ForEach-Object { $_ | ConvertFrom-Json })
   @($firstRequests | Where-Object method -eq 'account/read').Count | Should Be 2
   (Test-Path (Join-Path $api.CodeXHome 'subscription-requests.jsonl')) | Should Be $false
   $form.Controls.Find('SubscriptionDetails',$true)[0].Text | Should Match 'Подписка Pro Ultra'
   $form.Controls.Find('SubscriptionDetails',$true)[0].Text | Should Match 'Подписка до: 30.12.2026'
   $button.Enabled | Should Be $true
   $button.Text | Should Be 'Обновить все аккаунты'
  } finally {$form.Dispose()}
 }
 It 'executes the restart button instead of showing manual instructions' {
  $p=$script:flow.AddApi((New-ApiInput))
  $form=New-TestInstance 'CodexProfileSwitcher.MainForm' @($script:store,$script:secrets,$script:writer,$script:login,$script:launcher,$script:boundary)
  try {
   $button=$form.Controls.Find('RestartNativeCodex',$true)[0]
   $click=$button.GetType().GetMethod('OnClick',[Reflection.BindingFlags]'Instance,NonPublic')
   [void]$click.Invoke($button,@([EventArgs]::Empty))
   $script:boundary.Restarts | Should Be 1
   $script:boundary.RestartHome | Should Be $p.CodeXHome
   $script:boundary.Starts | Should Be 0
   $script:boundary.Message | Should Not Match 'Developer: Restart Extension Host'
   $form.Controls.Find('Footer',$true)[0].Text | Should Be 'fixture restarted'
  } finally {$form.Dispose()}
 }
}
