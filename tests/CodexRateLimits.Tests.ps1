. "$PSScriptRoot\TestBootstrap.ps1"

Add-Type -AssemblyName System.Web.Extensions

function Read-TestRateLimits {
    param([string]$Json)
    $snapshot = (New-Object System.Web.Script.Serialization.JavaScriptSerializer).DeserializeObject($Json)
    $parser = (Get-TestType 'CodexProfileSwitcher.CodexRateLimits').GetMethod('Parse', [Reflection.BindingFlags]'NonPublic, Static')
    $parser.Invoke($null, @($snapshot))
}

Describe 'Codex account rate limits' {
    It 'reads the Codex bucket and identifies windows by duration rather than their position' {
        $limits = Read-TestRateLimits @'
{
  "rateLimits": {"primary": {"usedPercent": 100, "windowDurationMins": 300}},
  "rateLimitsByLimitId": {
    "codex": {
      "primary": {"usedPercent": 48, "windowDurationMins": 10080, "resetsAt": 2208988800},
      "secondary": {"usedPercent": 0, "windowDurationMins": 300, "resetsAt": 1700000000}
    }
  }
}
'@
        $limits.FiveHours.UsedPercent | Should Be 0
        $limits.FiveHours.ResetsAtUtc.ToString('yyyy-MM-dd') | Should Be '2023-11-14'
        $limits.SevenDays.UsedPercent | Should Be 48
        $limits.SevenDays.ResetsAtUtc.ToString('yyyy-MM-dd') | Should Be '2040-01-01'
        $limits.UpdatedAtUtc.Kind | Should Be ([DateTimeKind]::Utc)
    }

    It 'keeps absent percentages and resets absent in the legacy response' {
        $limits = Read-TestRateLimits @'
{
  "rateLimits": {
    "primary": {"windowDurationMins": 300, "resetsAt": 1700000000},
    "secondary": {"usedPercent": 61, "windowDurationMins": 10080, "resetsAt": null}
  }
}
'@
        $limits.FiveHours | Should BeNullOrEmpty
        $limits.SevenDays.UsedPercent | Should Be 61
        $limits.SevenDays.ResetsAtUtc | Should BeNullOrEmpty
    }

    It 'does not label windows from another quota bucket as the Codex limits' {
        $limits = Read-TestRateLimits '{"rateLimits":{"limitId":"another_meter","primary":{"usedPercent":0,"windowDurationMins":300}}}'
        $limits.FiveHours | Should BeNullOrEmpty
        $limits.SevenDays | Should BeNullOrEmpty
        $limits.Message | Should Not BeNullOrEmpty
    }

    It 'reports no data for API profiles before starting a process' {
        $profile = New-TestProfile
        $profile.Kind = 'API'
        $reader = New-TestInstance 'CodexProfileSwitcher.CodexRateLimits' @()
        $limits = $reader.Read('C:\nonexistent\codex.exe', $profile)
        $limits.FiveHours | Should BeNullOrEmpty
        $limits.SevenDays | Should BeNullOrEmpty
        $limits.UpdatedAtUtc | Should BeNullOrEmpty
        $limits.Message | Should Match 'API'
    }

    It 'preserves an unknown reset count and displays the authoritative count even with fewer detail rows' {
        (Read-TestRateLimits '{"rateLimitResetCredits":null}').AvailableResets | Should BeNullOrEmpty
        (Read-TestRateLimits '{"rateLimitResetCredits":{"availableCount":0}}').AvailableResets | Should Be 0
        (Read-TestRateLimits '{"rateLimitResetCredits":{"availableCount":4,"credits":[]}}').AvailableResets | Should Be 4
    }

    It 'formats remaining percentages and reset times for profile rows' {
        $epoch = [datetime]::SpecifyKind([datetime]'1970-01-01', [DateTimeKind]::Utc)
        $hourReset = [long](([datetime]'2026-12-04 19:09').ToUniversalTime() - $epoch).TotalSeconds
        $weekReset = [long](([datetime]'2026-12-11 14:09').ToUniversalTime() - $epoch).TotalSeconds
        $limits = Read-TestRateLimits ('{"rateLimits":{"primary":{"usedPercent":79,"windowDurationMins":300,"resetsAt":' +
            $hourReset + '},"secondary":{"usedPercent":12,"windowDurationMins":10080,"resetsAt":' + $weekReset + '}}}')
        $formType = Get-TestType 'CodexProfileSwitcher.MainForm'
        $remaining = $formType.GetMethod('FormatCompactRemaining', [Reflection.BindingFlags]'Static,NonPublic')
        $remainingLabel = -join ([char[]](0x41E, 0x441, 0x442, 0x430, 0x43B, 0x43E, 0x441, 0x44C, 0x3A, 0x20))
        $remaining.Invoke($null, @($limits.PSObject.BaseObject)) | Should Be ($remainingLabel + '21%/88%')
        $resets = $formType.GetMethod('FormatCompactResets', [Reflection.BindingFlags]'Static,NonPublic')
        $resetLabel = -join ([char[]](0x421, 0x431, 0x440, 0x43E, 0x441, 0x3A, 0x20))
        $resets.Invoke($null, @($limits.PSObject.BaseObject)) | Should Be ($resetLabel + '19:09/11.12')
    }
}
