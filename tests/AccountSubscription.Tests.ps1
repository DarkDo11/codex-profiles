. (Join-Path $PSScriptRoot 'TestBootstrap.ps1')
Add-Type -AssemblyName System.Web.Extensions
. (Join-Path $PSScriptRoot 'SubscriptionTestTools.ps1')

function Read-SubscriptionTestData {
    param([string]$HomePath,[string]$AccountJson='{"account":{"type":"chatgpt","planType":"plus"}}',[AllowNull()][string]$LimitsPlan=$null)
    $response=(New-Object System.Web.Script.Serialization.JavaScriptSerializer).DeserializeObject($AccountJson)
    $type=Get-TestType 'CodexProfileSwitcher.AccountSubscription'
    $method=$type.GetMethod('Read',[Reflection.BindingFlags]'Static,NonPublic')
    $method.Invoke($null,@($HomePath,$response,$LimitsPlan))
}

Describe 'Account subscription data' {
    BeforeEach { $script:subscriptionHome=Join-Path $TestDrive ([Guid]::NewGuid().ToString('N')) }

    It 'reads the subscription end date rather than the authentication token expiry' {
        Write-SubscriptionTestAuth $script:subscriptionHome
        $data=Read-SubscriptionTestData $script:subscriptionHome
        $data.PlanName | Should Be 'Plus'
        $data.ActiveUntilUtc.ToString('yyyy-MM-dd HH:mm:ss') | Should Be '2026-12-30 09:19:31'
        $data.ActiveUntilUtc.Kind | Should Be ([DateTimeKind]::Utc)
    }

    It 'recognizes plan variants without guessing one from another' {
        $method=(Get-TestType 'CodexProfileSwitcher.AccountSubscription').GetMethod('DisplayPlan',[Reflection.BindingFlags]'Static,NonPublic')
        foreach($pair in @(@('pro_ultra','Pro Ultra'),@('pro','Pro'),@('prolite','Pro Lite'),@('promax','Pro Max'),@('free','Free'),@('business','Business'))) {
            $method.Invoke($null,@($pair[0])) | Should Be $pair[1]
        }
        $method.Invoke($null,@('unknown')) | Should BeNullOrEmpty
    }

    It 'keeps the specific account plan when the limits report only Pro' {
        Write-SubscriptionTestAuth $script:subscriptionHome -Plan 'pro_ultra'
        $data=Read-SubscriptionTestData $script:subscriptionHome -AccountJson '{"account":{"type":"chatgpt","planType":"pro_ultra"}}' -LimitsPlan 'pro'
        $data.PlanName | Should Be 'Pro Ultra'
        $data.ActiveUntilUtc.ToString('yyyy-MM-dd') | Should Be '2026-12-30'
    }

    It 'keeps the date unknown when the token has no subscription date' {
        Write-SubscriptionTestAuth $script:subscriptionHome -Until $null
        $data=Read-SubscriptionTestData $script:subscriptionHome
        $data.PlanName | Should Be 'Plus'
        $data.ActiveUntilUtc | Should BeNullOrEmpty
    }

    It 'does not use a date issued for another selected account or an older plan' {
        Write-SubscriptionTestAuth $script:subscriptionHome -Selected 'account-b'
        (Read-SubscriptionTestData $script:subscriptionHome).ActiveUntilUtc | Should BeNullOrEmpty
        Write-SubscriptionTestAuth $script:subscriptionHome
        $data=Read-SubscriptionTestData $script:subscriptionHome -AccountJson '{"account":{"type":"chatgpt","planType":"pro"}}'
        $data.PlanName | Should Be 'Pro'
        $data.ActiveUntilUtc | Should BeNullOrEmpty
    }

    It 'does not report a cached subscription when Codex reports signed out' {
        Write-SubscriptionTestAuth $script:subscriptionHome
        $data=Read-SubscriptionTestData $script:subscriptionHome -AccountJson '{"account":null}'
        $data.PlanName | Should BeNullOrEmpty
        $data.ActiveUntilUtc | Should BeNullOrEmpty
    }

    It 'keeps the authoritative plan when cached authentication is malformed' {
        [void][IO.Directory]::CreateDirectory($script:subscriptionHome)
        [IO.File]::WriteAllText((Join-Path $script:subscriptionHome 'auth.json'),'{"tokens":{"id_token":"invalid"}}')
        $data=Read-SubscriptionTestData $script:subscriptionHome
        $data.PlanName | Should Be 'Plus'
        $data.ActiveUntilUtc | Should BeNullOrEmpty
    }

    It 'shows the plan and subscription date in the profile using the client timezone' {
        Write-SubscriptionTestAuth $script:subscriptionHome -Plan 'pro_ultra' -Until '2026-12-30T22:30:00Z'
        $data=Read-SubscriptionTestData $script:subscriptionHome -AccountJson '{"account":{"type":"chatgpt","planType":"pro_ultra"}}'
        $type=Get-TestType 'CodexProfileSwitcher.MainForm'
        $format=$type.GetMethod('FormatSubscription',[Reflection.BindingFlags]'Static,NonPublic')
        $format.Invoke($null,@($data.PSObject.BaseObject)) | Should Be 'Подписка Pro Ultra'
        $format=$type.GetMethod('FormatSubscriptionEnd',[Reflection.BindingFlags]'Static,NonPublic')
        $format.Invoke($null,@($data.PSObject.BaseObject)) | Should Be 'Подписка до: 31.12.2026'
    }

    It 'still checks the subscription when the limits request fails' {
        Write-SubscriptionTestAuth $script:subscriptionHome
        [IO.File]::WriteAllText((Join-Path $script:subscriptionHome 'subscription-fixture.json'),'{"plan":"plus","failLimits":true}')
        $serverPath=New-SubscriptionTestServer $TestDrive
        $profile=New-TestProfile -CodeXHomePath $script:subscriptionHome
        $reader=New-TestInstance 'CodexProfileSwitcher.CodexRateLimits' @()
        $result=$reader.Read($serverPath,$profile,$true)
        $result.Subscription.PlanName | Should Be 'Plus'
        $result.Subscription.ActiveUntilUtc.ToString('yyyy-MM-dd') | Should Be '2026-12-30'
        $result.FiveHours | Should BeNullOrEmpty
        $result.Message | Should Not BeNullOrEmpty
    }

    It 'still checks limits when the subscription request fails' {
        Write-SubscriptionTestAuth $script:subscriptionHome
        [IO.File]::WriteAllText((Join-Path $script:subscriptionHome 'subscription-fixture.json'),'{"plan":"plus","failAccount":true}')
        $serverPath=New-SubscriptionTestServer $TestDrive
        $profile=New-TestProfile -CodeXHomePath $script:subscriptionHome
        $reader=New-TestInstance 'CodexProfileSwitcher.CodexRateLimits' @()
        $result=$reader.Read($serverPath,$profile,$true)
        $result.FiveHours.UsedPercent | Should Be 20
        $result.Subscription.Message | Should Not BeNullOrEmpty
    }
}
