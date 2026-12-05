. (Join-Path $PSScriptRoot 'TestBootstrap.ps1')
if (-not (Get-TestType 'MigrationEnvironment')) {
Add-Type -ReferencedAssemblies @((Get-TestType 'CodexProfileSwitcher.Profile').Assembly.Location,'System.dll') -TypeDefinition @'
using CodexProfileSwitcher;
public class MigrationEnvironment : IUserEnvironmentStore, IEnvironmentNotifier {
 public string Value; public int Notifications;
 public string Get(string name) { return Value; }
 public void Set(string name,string value) { Value=value; }
 public void NotifyEnvironmentChanged() { Notifications++; }
}
'@
}
Describe 'Managed home socket compatibility and migration' {
 BeforeEach {
  $script:fixture = Join-Path $env:TEMP ('c' + [Guid]::NewGuid().ToString('N').Substring(0,6))
  $script:metadata = Join-Path $script:fixture 'store'
  $script:shortRoot = Join-Path $script:fixture 'h'
  [void][IO.Directory]::CreateDirectory($script:fixture)
 }
 AfterEach {
  $resolved=[IO.Path]::GetFullPath($script:fixture)
  $tempRoot=[IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')+'\'
  if (-not $resolved.StartsWith($tempRoot,[StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid cleanup root' }
  if(Test-Path -LiteralPath $resolved){Remove-Item -LiteralPath $resolved -Recurse -Force}
 }
 It 'allocates distinct short homes whose real Codex control socket fits SUN_LEN' {
  $store=New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:metadata,(Join-Path $env:USERPROFILE '.cps\h'))
  $one=$store.CreateManagedHomePath('11111111-2222-4333-8444-555555555555')
  $socket=Join-Path $one 'app-server-control\app-server-control.sock'
  ([Text.Encoding]::UTF8.GetByteCount($socket) -lt 108) | Should Be $true
  $one | Should Not Be ($store.CreateManagedHomePath([Guid]::NewGuid().ToString('D')))
 }
 It 'rejects an oversized socket in UTF8 bytes rather than character count' {
  $type=Get-TestType 'CodexProfileSwitcher.ManagedHomePaths'
  $type | Should Not Be $null
  $unicode='C:\'+(('СЏ'*34)-join '')
  { $type::EnsureSocketFits($unicode) } | Should Throw
 }
 It 'rejects the exact legacy profile path that triggered Codex SUN_LEN' {
  $type=Get-TestType 'CodexProfileSwitcher.ManagedHomePaths'
  $legacy='C:\Users\UserX\AppData\Local\CodexProfileSwitcher\homes\11111111-2222-4333-8444-555555555555'
  $socket=Join-Path $legacy 'app-server-control\app-server-control.sock'
  [Text.Encoding]::UTF8.GetByteCount($socket) | Should Be 135
  { $type::EnsureSocketFits($legacy) } | Should Throw
 }
 It 'migrates signed-in and retained API data plus active environment without changing identity or secrets' {
  $store=New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:metadata,$script:shortRoot)
  $legacy=Join-Path $script:metadata 'homes\11111111-2222-4333-8444-555555555555'
  [void][IO.Directory]::CreateDirectory($legacy)
  [IO.File]::WriteAllText((Join-Path $legacy 'auth.json'),'account-fixture')
  [IO.File]::WriteAllText((Join-Path $legacy 'config.toml'),'profile-fixture')
  $p=New-TestProfile -Id '11111111-2222-4333-8444-555555555555' -CodeXHomePath $legacy
  $store.Add($p);$store.SetActiveProfileId($p.Id)
  $before=Get-TestHomeFingerprint $legacy
  $retained=New-TestProfile -CodeXHomePath (Join-Path $script:metadata ('homes\'+[Guid]::NewGuid().ToString('D')))
  $retained.Kind='API';[void][IO.Directory]::CreateDirectory($retained.CodeXHome)
  [IO.File]::WriteAllText((Join-Path $retained.CodeXHome 'config.toml'),'api-fixture')
  $store.Add($retained)
  $secrets=New-TestInstance 'CodexProfileSwitcher.SecretStore' @($script:metadata)
  $secrets.Save($retained.Id,'migration-secret');$store.Remove($retained.Id)
  $envBoundary=New-Object MigrationEnvironment;$envBoundary.Value=$legacy
  $store.MigrateManagedHomes($envBoundary,$envBoundary)
  $migrated=@($store.Load())[0]
  $migrated.Id | Should Be $p.Id
  $migrated.CodeXHome | Should Not Be $legacy
  (Get-TestHomeFingerprint $migrated.CodeXHome) | Should Be $before
  $store.GetActiveProfileId() | Should Be $p.Id
  $envBoundary.Value | Should Be $migrated.CodeXHome
  $envBoundary.Notifications | Should Be 1
  (Get-Item -LiteralPath $legacy -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) | Should Be $true
  [IO.File]::ReadAllText((Join-Path $legacy 'auth.json')) | Should Be 'account-fixture'
  [IO.File]::ReadAllText((Join-Path $legacy 'config.toml')) | Should Be 'profile-fixture'
  $token=Get-TestType 'CodexProfileSwitcher.TokenCommand';$out=New-Object IO.StringWriter;$err=New-Object IO.StringWriter
  $token::Run($retained.Id,$secrets,$out,$err) | Should Be 0
  $out.ToString() | Should Be 'migration-secret'
  $store.MigrateManagedHomes($envBoundary,$envBoundary)
  @($store.Load())[0].CodeXHome | Should Be $migrated.CodeXHome
  $envBoundary.Notifications | Should Be 2
 }
 It 'preserves external homes and does not overwrite colliding destinations' {
  $store=New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:metadata,$script:shortRoot)
  $p=New-TestProfile -Id '11111111-2222-4333-8444-555555555555' -CodeXHomePath (Join-Path $script:metadata 'homes\legacy')
  [void][IO.Directory]::CreateDirectory($p.CodeXHome);$store.Add($p)
  $collision=Join-Path $script:shortRoot '111111112222'
  [void][IO.Directory]::CreateDirectory($collision);[IO.File]::WriteAllText((Join-Path $collision 'keep'),'untouched')
  $external=New-TestProfile -CodeXHomePath (Join-Path $script:fixture 'external') -IsExternalHome $true
  [void][IO.Directory]::CreateDirectory($external.CodeXHome);$store.Add($external)
  $envBoundary=New-Object MigrationEnvironment
  $store.MigrateManagedHomes($envBoundary,$envBoundary)
  $loaded=@($store.Load())
  ($loaded|Where-Object Id -eq $p.Id).CodeXHome | Should Not Be $collision
  ($loaded|Where-Object Id -eq $external.Id).CodeXHome | Should Be $external.CodeXHome
  [IO.File]::ReadAllText((Join-Path $collision 'keep')) | Should Be 'untouched'
 }
 It 'rolls back data and environment if the profile registry cannot be replaced' {
  $store=New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:metadata,$script:shortRoot)
  $legacy=Join-Path $script:metadata 'homes\legacy';[void][IO.Directory]::CreateDirectory($legacy)
  [IO.File]::WriteAllText((Join-Path $legacy 'auth.json'),'preserved')
  $p=New-TestProfile -CodeXHomePath $legacy;$store.Add($p)
  $envBoundary=New-Object MigrationEnvironment;$envBoundary.Value=$legacy
  $locked=[IO.File]::Open((Join-Path $script:metadata 'profiles.xml'),[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
  try { { $store.MigrateManagedHomes($envBoundary,$envBoundary) } | Should Throw } finally {$locked.Dispose()}
  @($store.Load())[0].CodeXHome | Should Be $legacy
  [IO.File]::ReadAllText((Join-Path $legacy 'auth.json')) | Should Be 'preserved'
  $envBoundary.Value | Should Be $legacy
 }
 It 'removes only the generated legacy alias on confirmed managed-profile deletion' {
  $store=New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:metadata,$script:shortRoot)
  $legacy=Join-Path $script:metadata 'homes\11111111-2222-4333-8444-555555555555'
  [void][IO.Directory]::CreateDirectory($legacy)
  [IO.File]::WriteAllText((Join-Path $legacy 'config.toml'),'api-data')
  $p=New-TestProfile -Id '11111111-2222-4333-8444-555555555555' -CodeXHomePath $legacy
  $p.Kind='API';$store.Add($p)
  $store.MigrateManagedHomes((New-Object MigrationEnvironment),(New-Object MigrationEnvironment))
  $migrated=@($store.Load())[0]
  $store.DeleteManagedProfileData($migrated.Id)
  (Test-Path -LiteralPath $legacy) | Should Be $false
  @([IO.Directory]::EnumerateFileSystemEntries((Split-Path $legacy -Parent)) | Where-Object { $_ -eq $legacy }).Count | Should Be 0
  (Test-Path -LiteralPath $migrated.CodeXHome) | Should Be $false
 }
 It 'recovers a persisted migration intent after interruption before move and after move before alias' {
  $store=New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($script:metadata,$script:shortRoot)
  $legacy=Join-Path $script:metadata 'homes\11111111-2222-4333-8444-555555555555'
  [void][IO.Directory]::CreateDirectory($legacy)
  [IO.File]::WriteAllText((Join-Path $legacy 'auth.json'),'crash-safe-auth')
  $p=New-TestProfile -Id '11111111-2222-4333-8444-555555555555' -CodeXHomePath $legacy
  $store.Add($p)
  $target=$store.CreateManagedHomePath($p.Id)
  $p.LegacyHomeAlias=$legacy;$p.CodeXHome=$target
  $store.Save((New-TestProfileList @($p)))
  $envBoundary=New-Object MigrationEnvironment;$envBoundary.Value=$legacy
  $store.MigrateManagedHomes($envBoundary,$envBoundary)
  $paths=Get-TestType 'CodexProfileSwitcher.ManagedHomePaths'
  $paths.GetMethod('IsJunctionTo').Invoke($null,[object[]]@([string]$legacy,[string]$target)) | Should Be $true
  [IO.File]::ReadAllText((Join-Path $target 'auth.json')) | Should Be 'crash-safe-auth'
  $envBoundary.Value | Should Be $target

  [void][IO.Directory]::Delete($legacy,$false)
  [IO.File]::WriteAllText((Join-Path $target 'state.sqlite'),'after-move-crash')
  $envBoundary.Value=$legacy
  $store.MigrateManagedHomes($envBoundary,$envBoundary)
  $paths=Get-TestType 'CodexProfileSwitcher.ManagedHomePaths'
  $paths.GetMethod('IsJunctionTo').Invoke($null,[object[]]@([string]$legacy,[string]$target)) | Should Be $true
  [IO.File]::ReadAllText((Join-Path $legacy 'state.sqlite')) | Should Be 'after-move-crash'
  $envBoundary.Value | Should Be $target
 }
}
