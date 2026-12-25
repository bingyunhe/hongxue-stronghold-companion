$testGroupNames = 1..6 | ForEach-Object { "shard-$_" }
$themeClass = 'HongxueCompanion.Tests.Views.ThemeAndHighlightTests'
$splitClasses = @(
    $themeClass
    'HongxueCompanion.Tests.Services.ShopReaderTests'
    'HongxueCompanion.Tests.Services.UpdateScriptExecutionTests'
    'HongxueCompanion.Tests.Views.SklandHistoryViewTests'
)

function Get-TestBaseFilter {
    param([Parameter(Mandatory)][ValidateSet('full', 'representative')][string]$ThemeScope)

    $public = 'Category!=LocalScreenshot'
    if ($ThemeScope -eq 'full') { return $public }
    return "$public&(FullyQualifiedName!~$themeClass.|(DisplayName!~theme: Terminal&DisplayName!~theme: Ursus))"
}

function Get-TestGroups {
    param(
        [Parameter(Mandatory)][string[]]$Names,
        [Parameter(Mandatory)][string]$BaseFilter
    )

    $counts = [Collections.Generic.Dictionary[string, int]]::new([StringComparer]::Ordinal)
    foreach ($name in $Names) {
        $method = $name.Split('(', 2)[0]
        if ($method -notmatch '^\w+(?:\.\w+)+$') { throw "Unsupported test name: $name" }
        $class = $method.Substring(0, $method.LastIndexOf('.'))
        $key = if ($class -cin $splitClasses) { $method } else { $class }
        if (-not $counts.ContainsKey($key)) { $counts[$key] = 0 }
        $counts[$key]++
    }

    # Mean seconds per case from PR #74 TRX and v1.13.2 local regressions normalized to CI timings.
    $weights = Get-Content "$PSScriptRoot/test-weights.json" -Raw | ConvertFrom-Json -AsHashtable
    $jobs = foreach ($key in $counts.Keys) {
        $perCase = if ($weights.Contains($key)) { [Math]::Round([decimal]$weights[$key], 4) } else { 0.03d }
        [pscustomobject]@{ Key = $key; Seconds = $perCase * $counts[$key] }
    }
    $jobs = @($jobs)
    [Array]::Sort($jobs, [Comparison[object]]{
        param($a, $b)
        $order = $b.Seconds.CompareTo($a.Seconds)
        if ($order -ne 0) { return $order }
        return [StringComparer]::Ordinal.Compare($a.Key, $b.Key)
    })

    # Reserve time for script/delta checks and portable launcher checks.
    [decimal[]]$loads = 15, 20, 0, 0, 0, 0
    $buckets = foreach ($group in $testGroupNames) {
        [pscustomobject]@{ Group = $group; Count = 0; Seconds = 0; Terms = @(); Filter = $null }
    }
    $empty = $buckets.Count
    $remaining = $jobs.Count
    foreach ($job in $jobs) {
        $target = -1
        for ($i = 0; $i -lt $buckets.Count; $i++) {
            # On small suites, reserve one key for each still-empty runner when possible.
            if ($remaining -le $empty -and $buckets[$i].Count) { continue }
            if ($target -lt 0 -or $loads[$i] -lt $loads[$target]) { $target = $i }
        }
        $bucket = $buckets[$target]
        if (!$bucket.Count) { $empty-- }
        $remaining--
        $key = $job.Key
        $bucket.Count += $counts[$key]
        $loads[$target] += $job.Seconds
        $bucket.Seconds = $loads[$target]
        # xUnit's FullyQualifiedName omits theory arguments. Equality separates Foo from FooBar.
        $bucket.Terms += if ($key.Substring(0, $key.LastIndexOf('.')) -cin $splitClasses) {
            "FullyQualifiedName=$key"
        } else {
            "FullyQualifiedName~$key."
        }
    }

    $groups = [ordered]@{}
    foreach ($bucket in $buckets) {
        if (!$bucket.Count) { continue }
        $bucket.Filter = "$BaseFilter&($($bucket.Terms -join '|'))"
        $groups[$bucket.Group] = $bucket
    }
    return $groups
}
