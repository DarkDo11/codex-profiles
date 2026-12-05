function Write-SubscriptionTestAuth {
    param([string]$HomePath,[string]$Plan='plus',[AllowNull()][string]$Until='2026-12-30T09:19:31Z',[string]$Selected='account-a',[string]$TokenAccount='account-a')
    [void][IO.Directory]::CreateDirectory($HomePath)
    $json=New-Object System.Web.Script.Serialization.JavaScriptSerializer
    $claims=@{ exp=1796428800; 'https://api.openai.com/auth'=@{
        chatgpt_account_id=$TokenAccount; chatgpt_plan_type=$Plan; chatgpt_subscription_active_until=$Until;
        chatgpt_subscription_last_checked='2026-12-05T01:00:00Z'
    } }
    $payload=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json.Serialize($claims))).TrimEnd('=').Replace('+','-').Replace('/','_')
    [IO.File]::WriteAllText((Join-Path $HomePath 'auth.json'),$json.Serialize(@{tokens=@{account_id=$Selected;id_token=('e30.'+$payload+'.fixture')}}))
}

function New-SubscriptionTestServer {
    param([string]$Root)
    [void][IO.Directory]::CreateDirectory($Root)
    $serverPath=Join-Path $Root ('SubscriptionTestServer.' + [Guid]::NewGuid().ToString('N') + '.exe')
    $serverSource=Join-Path $PSScriptRoot 'fixtures\SubscriptionServer.cs'
    $result=& $compiler /nologo /target:exe ('/out:'+$serverPath) /reference:System.Web.Extensions.dll $serverSource 2>&1
    if($LASTEXITCODE){throw ($result -join [Environment]::NewLine)}
    return $serverPath
}

function Wait-SubscriptionUiTask {
    param($Task)
    $deadline=[DateTime]::UtcNow.AddSeconds(30)
    while(-not $Task.IsCompleted -and [DateTime]::UtcNow -lt $deadline) {
        [System.Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 10
    }
    if(-not $Task.IsCompleted){throw 'Subscription UI task did not complete.'}
    [void]$Task.GetAwaiter().GetResult()
}
