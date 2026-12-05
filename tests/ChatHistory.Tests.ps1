. (Join-Path $PSScriptRoot 'TestBootstrap.ps1')

Describe 'Cross-profile Codex history' {
    It 'normalizes Codex extended paths for a Framework WinExe' {
        $type=Get-TestType 'CodexProfileSwitcher.SharedHistory'
        $method=$type.GetMethod('FileSystemPath',[Reflection.BindingFlags]'Static,NonPublic')
        $method.Invoke($null,@('\\?\C:\Users\test\sessions\chat.jsonl')) | Should Be 'C:\Users\test\sessions\chat.jsonl'
        $method.Invoke($null,@('\\?\UNC\server\share\chat.jsonl')) | Should Be '\\server\share\chat.jsonl'
        $method.Invoke($null,@('C:\Users\test\sessions\chat.jsonl')) | Should Be 'C:\Users\test\sessions\chat.jsonl'
    }
    It 'lists a saved chat and opens its history in an independent destination thread' {
        $discovery = New-TestInstance 'CodexProfileSwitcher.WindowsClientDiscovery' @()
        $kind = Get-TestType 'CodexProfileSwitcher.ClientKind'
        $codex = $discovery.FindClient($kind::CodexCli)
        if (-not $codex.IsAvailable -or (& $codex.ExecutablePath --version) -notmatch '0\.173\.0') {
            Set-TestInconclusive -Message 'The integration test requires installed Codex CLI 0.173.0.'
            return
        }

        $source = New-TestProfile -Name 'Source' -CodeXHomePath (Join-Path $TestDrive 'chat-source')
        $destination = New-TestProfile -Name 'Destination' -CodeXHomePath (Join-Path $TestDrive 'chat-destination')
        foreach ($profile in @($source, $destination)) {
            [void][IO.Directory]::CreateDirectory($profile.CodeXHome)
            $provider = $profile.Name.ToLowerInvariant()
            $config = @"
model = "gpt-5.3-codex"
model_provider = "$provider"
[model_providers.$provider]
name = "$provider"
base_url = "http://127.0.0.1:1/v1"
wire_api = "responses"
"@
            [IO.File]::WriteAllText((Join-Path $profile.CodeXHome 'config.toml'), $config)
        }

        $id = [Guid]::NewGuid().ToString('D')
        $turn = [Guid]::NewGuid().ToString('D')
        $time = '2026-01-03T11:00:00Z'
        $folder = Join-Path $source.CodeXHome 'sessions\2026\01\03'
        [void][IO.Directory]::CreateDirectory($folder)
        $path = Join-Path $folder "rollout-2026-01-03T11-00-00-$id.jsonl"
        Add-Type -AssemblyName System.Web.Extensions
        $json = [System.Web.Script.Serialization.JavaScriptSerializer]::new()
        $cwd = $json.Serialize([string]$TestDrive)
        $lines = @"
{"timestamp":"$time","type":"session_meta","payload":{"session_id":"$id","id":"$id","timestamp":"$time","cwd":$cwd,"originator":"codex","cli_version":"0.173.0","model_provider":"source","source":"cli"}}
{"timestamp":"$time","type":"event_msg","payload":{"type":"task_started","turn_id":"$turn","model_context_window":null}}
{"timestamp":"$time","type":"event_msg","payload":{"type":"user_message","message":"fixture question","text_elements":[],"local_images":[]}}
{"timestamp":"$time","type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"fixture question"}]}}
{"timestamp":"$time","type":"event_msg","payload":{"type":"agent_message","message":"fixture answer"}}
{"timestamp":"$time","type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"fixture answer"}]}}
{"timestamp":"$time","type":"event_msg","payload":{"type":"task_complete","turn_id":"$turn","last_agent_message":"fixture answer"}}
"@
        [IO.File]::WriteAllText($path, $lines + "`n", [Text.UTF8Encoding]::new($false))
        $before = (Get-FileHash -LiteralPath $path).Hash

        $historyType = Get-TestType 'CodexProfileSwitcher.ChatHistory'
        $flags = [Reflection.BindingFlags]'Instance,NonPublic'
        $history = [Activator]::CreateInstance($historyType, $flags, $null, @($codex.ExecutablePath), $null)
        $listed = @($historyType.GetMethod('List', $flags).Invoke($history, @($source)))
        $listed.Count | Should Be 1
        $continue = $historyType.GetMethod('Continue', $flags)
        $continue.Invoke($history, @($listed[0], $source)) | Should Be $id
        $copy = $continue.Invoke($history, @($listed[0], $destination))
        $copy | Should Not Be $id
        (Get-FileHash -LiteralPath $path).Hash | Should Be $before

        $appServer = New-TestInstance 'CodexProfileSwitcher.CodexAppServer' @($codex.ExecutablePath, $destination.CodeXHome)
        try {
            $list = $appServer.Request('thread/list', @{ useStateDbOnly = $true; sourceKinds = @('cli', 'vscode') })
            @($list['data'] | ForEach-Object { $_['id'] }) | Should Be $copy
            $resume = $appServer.Request('thread/resume', @{ threadId = $copy })
            $resume['modelProvider'] | Should Be 'destination'
            $items = @($resume['thread']['turns'] | ForEach-Object { $_['items'] })
            $items[0]['content'][0]['text'] | Should Be 'fixture question'
            $items[1]['text'] | Should Be 'fixture answer'
        }
        finally { $appServer.Dispose() }
    }

    It 'lists and resumes the same chat with a shared SQLite home and separate providers' {
        $discovery = New-TestInstance 'CodexProfileSwitcher.WindowsClientDiscovery' @()
        $kind = Get-TestType 'CodexProfileSwitcher.ClientKind'
        $codex = $discovery.FindClient($kind::CodexCli)
        if (-not $codex.IsAvailable -or (& $codex.ExecutablePath --version) -notmatch '0\.173\.0') {
            Set-TestInconclusive -Message 'The integration test requires installed Codex CLI 0.173.0.'
            return
        }

        $source = New-TestProfile -Name 'Source' -CodeXHomePath (Join-Path $TestDrive 'shared-chat-source')
        $destination = New-TestProfile -Name 'Destination' -CodeXHomePath (Join-Path $TestDrive 'shared-chat-destination')
        Add-Type -AssemblyName System.Web.Extensions
        $json = [System.Web.Script.Serialization.JavaScriptSerializer]::new()
        foreach ($profile in @($source, $destination)) {
            [void][IO.Directory]::CreateDirectory($profile.CodeXHome)
            $provider = $profile.Name.ToLowerInvariant()
            [IO.File]::WriteAllText((Join-Path $profile.CodeXHome 'config.toml'), @"
model = "gpt-5.3-codex"
model_provider = "$provider"
[model_providers.$provider]
name = "$provider"
base_url = "http://127.0.0.1:1/v1"
wire_api = "responses"
"@)
        }

        $id = [Guid]::NewGuid().ToString('D')
        $turn = [Guid]::NewGuid().ToString('D')
        $time = '2026-01-03T11:00:00Z'
        $sessionRoot = Join-Path $source.CodeXHome 'sessions\2026\01\03'
        [void][IO.Directory]::CreateDirectory($sessionRoot)
        $path = Join-Path $sessionRoot "rollout-2026-01-03T11-00-00-$id.jsonl"
        $cwd = $json.Serialize([string]$TestDrive)
        $lines = @"
{"timestamp":"$time","type":"session_meta","payload":{"session_id":"$id","id":"$id","timestamp":"$time","cwd":$cwd,"originator":"codex","cli_version":"0.173.0","model_provider":"source","source":"cli"}}
{"timestamp":"$time","type":"event_msg","payload":{"type":"task_started","turn_id":"$turn","model_context_window":null}}
{"timestamp":"$time","type":"event_msg","payload":{"type":"user_message","message":"shared history fixture","text_elements":[],"local_images":[]}}
{"timestamp":"$time","type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"shared history fixture"}]}}
{"timestamp":"$time","type":"event_msg","payload":{"type":"agent_message","message":"shared history answer"}}
{"timestamp":"$time","type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"shared history answer"}]}}
{"timestamp":"$time","type":"event_msg","payload":{"type":"task_complete","turn_id":"$turn","last_agent_message":"shared history answer"}}
"@
        [IO.File]::WriteAllText($path, $lines + "`n", [Text.UTF8Encoding]::new($false))
        $flags = [Reflection.BindingFlags]'Instance,NonPublic'
        $historyType = Get-TestType 'CodexProfileSwitcher.ChatHistory'
        $history = [Activator]::CreateInstance($historyType, $flags, $null, @($codex.ExecutablePath), $null)
        @($historyType.GetMethod('List', $flags).Invoke($history, @($source))).Count | Should Be 1
        $nativeSource = New-TestInstance 'CodexProfileSwitcher.CodexAppServer' @($codex.ExecutablePath, $source.CodeXHome, $true)
        try {
            $native = $nativeSource.Request('thread/resume', @{ threadId=$id; config=@{ 'features.paginated_history'=$true } })
            $native['thread']['id'] | Should Be $id
        } finally { $nativeSource.Dispose() }
        $sourceHash = (Get-FileHash -LiteralPath $path).Hash
        $storeRoot = Join-Path $TestDrive 'shared-store'
        $store = New-TestInstance 'CodexProfileSwitcher.ProfileStore' @($storeRoot)
        $store.Add($source); $store.Add($destination)
        $sharedType = Get-TestType 'CodexProfileSwitcher.SharedHistory'
        $shared = [Activator]::CreateInstance($sharedType, $flags, $null, @($store.PSObject.BaseObject), $null)
        $enable = $sharedType.GetMethod('Enable', $flags, $null, [Type[]]@(), $null)
        [void]$enable.Invoke($shared,@())
        (Test-Path (Join-Path $storeRoot 'history\state_5.sqlite')) | Should Be $true
        (Get-FileHash -LiteralPath $path).Hash | Should Be $sourceHash
        $appServer = New-TestInstance 'CodexProfileSwitcher.CodexAppServer' @($codex.ExecutablePath, $destination.CodeXHome)
        try {
            $listed = $appServer.Request('thread/list', @{ useStateDbOnly=$true; modelProviders=$null })
            @($listed['data']).Count | Should Be 1
            $listed['data'][0]['id'] | Should Be $id
            [IO.Path]::GetFileName($listed['data'][0]['path']) | Should Be ([IO.Path]::GetFileName($path))
            $resumed = $appServer.Request('thread/resume', @{ threadId=$id })
            $resumed['thread']['id'] | Should Be $id
            $resumed['modelProvider'] | Should Be 'cps'
            $items = @($resumed['thread']['turns'] | ForEach-Object { $_['items'] })
            $items[0]['content'][0]['text'] | Should Be 'shared history fixture'
            $items[1]['text'] | Should Be 'shared history answer'
        } finally { $appServer.Dispose() }
        $filesBefore = @(Get-ChildItem (Join-Path $storeRoot 'history\sessions') -File -Recurse).Count
        [void]$enable.Invoke($shared,@())
        @(Get-ChildItem (Join-Path $storeRoot 'history\sessions') -File -Recurse).Count | Should Be $filesBefore
        $sourceServer = New-TestInstance 'CodexProfileSwitcher.CodexAppServer' @($codex.ExecutablePath,$source.CodeXHome)
        try {
            $same = $sourceServer.Request('thread/list', @{ useStateDbOnly=$true; modelProviders=$null })
            @($same['data'] | ForEach-Object { $_['id'] }) | Should Be $id
        } finally { $sourceServer.Dispose() }
    }
}
