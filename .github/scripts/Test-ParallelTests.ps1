$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
$root = Join-Path $temporaryRoot ('parallel-tests-' + [Guid]::NewGuid().ToString('N'))
$savedSummary = $env:GITHUB_STEP_SUMMARY
$env:GITHUB_STEP_SUMMARY = $null
New-Item -ItemType Directory -Path $root | Out-Null
try {
    . "$PSScriptRoot/Get-TestGroups.ps1"
    $workflow = Get-Content -LiteralPath "$PSScriptRoot/../workflows/pr-tests.yml" -Raw
    $matrix = [regex]::Match($workflow, '(?m)^\s+group: \[(.+)\]').Groups[1].Value
    if ($matrix -cne ($testGroupNames -join ', ')) { throw 'The PR matrix and test filters differ.' }
    $scopeScript = "$PSScriptRoot/Get-ThemeScope.ps1"
    $ordinary = @('src/Other/Styles.xaml', 'docs/CHANGELOG.md', 'src/TerminalTests.cs')
    if ((& $scopeScript -Paths $ordinary) -ne 'representative') { throw 'Ordinary PR requires one theme.' }
    if ((& $scopeScript -Paths $ordinary -FullThemes) -ne 'full') { throw 'Missing full-themes override.' }
    foreach ($path in @('src/HongxueCompanion.App/Resources/Themes/Closure/Day.xaml',
        'src/HongxueCompanion.App/Resources/Styles.xaml', 'tools/gen_themes.py',
        'RELEASE_NOTES.md', 'CHANGELOG.md', 'data/update-history.json',
        '.github/workflows/pr-tests.yml', '.github/scripts/test-weights.json')) {
        if ((& $scopeScript -Paths ($ordinary + $path)) -ne 'full') { throw "Expected full coverage for $path" }
    }

    $full = Get-TestBaseFilter full
    $sample = Get-TestBaseFilter representative
    if ($full -cne 'Category!=LocalScreenshot' -or
        $sample -cne "$full&(FullyQualifiedName!~$themeClass.|(DisplayName!~theme: Terminal&DisplayName!~theme: Ursus))") {
        throw 'Unexpected public theme filter.'
    }
    $names = @("$themeClass.Foo(theme: Closure, night: True)", "$themeClass.FooBar",
        'Tests.Terminal.A', 'Tests.Terminal.B', 'Tests.Terminal.C', 'Tests.Ursus.A',
        'Tests.Other.A', 'Tests.Last.A', 'Tests.Z.A', 'Tests.a.A')
    $plan = Get-TestGroups $names $sample
    [Array]::Reverse($names)
    $reverse = Get-TestGroups $names $sample
    if ($plan.Count -ne 6 -or $plan['shard-3'].Terms[0] -cne 'FullyQualifiedName~Tests.Terminal.' -or
        $plan['shard-4'].Terms[0] -cne "FullyQualifiedName=$themeClass.Foo") {
        throw 'Unexpected LPT, ordinal tie-break or initial runner load.'
    }
    foreach ($group in $testGroupNames) {
        if ($plan[$group].Filter -cne $reverse[$group].Filter -or !$plan[$group].Count) {
            throw "Empty or non-deterministic shard: $group"
        }
    }
    foreach ($name in $names) {
        $method = $name.Split('(', 2)[0]
        $matchesFound = @($plan.Values.Terms | Where-Object {
            $_ -ceq "FullyQualifiedName=$method" -or
                ($_.StartsWith('FullyQualifiedName~') -and $method.Contains($_.Split('~')[1]))
        })
        if ($matchesFound.Count -ne 1) { throw "Expected exactly one shard term for $name" }
    }
    foreach ($class in $splitClasses) {
        $split = Get-TestGroups @("$class.Foo(x: 1)", "$class.Foo(x: 2)", "$class.FooBar") $full
        $foo = @($split.Values | Where-Object { $_.Terms -ccontains "FullyQualifiedName=$class.Foo" })
        if ($split.Count -ne 2 -or $foo.Count -ne 1 -or $foo[0].Count -ne 2 -or
            $split.Values.Terms -cnotcontains "FullyQualifiedName=$class.FooBar") {
            throw "Expected exact method filters keeping theory rows together: $class"
        }
    }
    $tiny = Get-TestGroups @('Tests.Only.A') $full
    if ($tiny.Count -ne 1 -or $tiny.Values[0].Count -ne 1) { throw 'Invalid small suite fallback.' }
    Write-Output 'PASS theme scope, deterministic LPT, disjoint filters and small suite'

    $cases = @('valid', 'truncated-names', 'unicode-display', 'missing', 'duplicate', 'unexpected', 'failed', 'empty-group', 'skipped-group', 'missing-trx', 'empty-discovery')
    foreach ($case in $cases) {
        $folder = Join-Path $root $case
        New-Item -ItemType Directory -Path $folder | Out-Null
        $expected = @('Core.Pass', 'Core.Skip', 'Ui.A', 'Ui.B', 'Ui.C', 'Ui.D', 'Update.Pass')
        $groups = [ordered]@{
            'shard-1' = @(@{Name='Core.Pass'; Outcome='Passed'}, @{Name='Core.Skip'; Outcome='NotExecuted'})
            'shard-2' = @(@{Name='Ui.A'; Outcome='Passed'})
            'shard-3' = @(@{Name='Ui.B'; Outcome='Passed'})
            'shard-4' = @(@{Name='Ui.C'; Outcome='Passed'})
            'shard-5' = @(@{Name='Ui.D'; Outcome='Passed'})
            'shard-6' = @(@{Name='Update.Pass'; Outcome='Passed'})
        }
        switch ($case) {
            'truncated-names' { $expected += 'Core.Pass'; $groups['shard-1'] += @{Name='Core.Pass'; Outcome='Passed'} }
            'unicode-display' { $expected[0] = 'Core.🎆'; $groups['shard-1'][0].Name = 'Core.\ud83c\udf86' }
            'missing' { $expected += 'Missing.Pass' }
            'duplicate' { $groups['shard-3'] += @{Name='Ui.A'; Outcome='Passed'} }
            'unexpected' { $groups['shard-4'] += @{Name='Unexpected.Pass'; Outcome='Passed'} }
            'failed' { $groups['shard-2'][0].Outcome = 'Failed' }
            'empty-group' { $groups['shard-3'] = @() }
            'skipped-group' { $groups['shard-4'][0].Outcome = 'NotExecuted' }
            'empty-discovery' { $expected = @() }
        }
        [IO.File]::WriteAllLines((Join-Path $folder 'expected-tests.txt'), [string[]]$expected)
        foreach ($group in $groups.Keys) {
            $groupFolder = Join-Path $folder $group
            New-Item -ItemType Directory -Path $groupFolder | Out-Null
            if ($case -eq 'missing-trx' -and $group -eq 'shard-6') { continue }
            $index = 0
            $results = $groups[$group] | ForEach-Object {
                '<UnitTestResult testId="{0}:{1}" testName="{2}" outcome="{3}" duration="00:00:00.2500000" />' -f $group, $index++, $_.Name, $_.Outcome
            }
            '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Times start="2026-11-16T00:00:00Z" finish="2026-11-16T00:00:01Z"/><Results>{0}</Results></TestRun>' -f ($results -join '') |
                Set-Content -LiteralPath (Join-Path $groupFolder 'tests.trx')
        }
        $rejected = $false
        try { & "$PSScriptRoot/Write-TestTimingSummary.ps1" -ResultsDirectory $folder *> $null }
        catch { $rejected = $true; if ($case -in @('valid', 'truncated-names', 'unicode-display')) { throw } }
        if ($rejected -ne ($case -notin @('valid', 'truncated-names', 'unicode-display'))) { throw "Incorrect parallel test decision: $case" }
        if ($case -in @('valid', 'truncated-names', 'unicode-display')) {
            $report = Get-Content -LiteralPath (Join-Path $folder 'timing-summary.json') -Raw | ConvertFrom-Json
            $extra = [int]($case -eq 'truncated-names')
            if ($report.Executed -ne (7 + $extra) -or $report.Passed -ne (6 + $extra) -or $report.Skipped -ne 1 -or $report.Failed -ne 0) {
                throw 'Incorrect test counts in timing summary.'
            }
        }
        Write-Output "PASS $case"
    }
    Write-Output "$($cases.Count) parallel test coverage cases passed."

    $summaryCases = @('failed-with-attachments', 'passed-without-attachments', 'crash-without-trx', 'incomplete-trx')
    foreach ($case in $summaryCases) {
        $folder = Join-Path $root $case
        $ui = [IO.Directory]::CreateDirectory((Join-Path $folder 'ui/nested')).FullName
        $trxPath = Join-Path $folder 'tests.trx'
        $stepSummary = Join-Path $folder 'step-summary.md'
        'Existing step summary' | Set-Content -LiteralPath $stepSummary
        'ordinary' | Set-Content -LiteralPath (Join-Path $ui 'normal.png')
        $result = '<UnitTestResult testName="Ui.Pass" outcome="Passed" />'
        if ($case -eq 'failed-with-attachments') {
            $stack = (1..7 | ForEach-Object { "stack-frame-$_" }) -join "`n"
            $result += "<UnitTestResult testName=`"Ui.Fail &lt;case&gt;`" outcome=`"Failed`"><Output><ErrorInfo><Message>Probe failure</Message><StackTrace>$stack</StackTrace></ErrorInfo></Output></UnitTestResult>"
            '{}' | Set-Content -LiteralPath (Join-Path $ui 'failure-probe.json')
            'png' | Set-Content -LiteralPath (Join-Path $ui 'failure-probe.png')
        }
        if ($case -ne 'crash-without-trx') {
            '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>{0}</Results></TestRun>' -f $result |
                Set-Content -LiteralPath $trxPath
        }
        if ($case -eq 'incomplete-trx') { '<TestRun>' | Set-Content -LiteralPath $trxPath }
        if ($case -ne 'passed-without-attachments') { 'crash' | Set-Content -LiteralPath (Join-Path $folder 'windows-errors.log') }

        if ($case -eq 'failed-with-attachments') {
            $env:GITHUB_STEP_SUMMARY = $stepSummary
            & "$PSScriptRoot/Write-TestFailureSummary.ps1" -Group shard-5 -ResultsDirectory $folder
            $env:GITHUB_STEP_SUMMARY = $null
        } else {
            & "$PSScriptRoot/Write-TestFailureSummary.ps1" -Group shard-1 -ResultsDirectory $folder -StepSummaryPath $stepSummary
        }
        $summary = Get-Content -LiteralPath (Join-Path $folder 'failure-summary.md') -Raw
        $appended = Get-Content -LiteralPath $stepSummary -Raw
        if (-not $appended.StartsWith('Existing step summary') -or -not $appended.EndsWith($summary) -or $summary.Contains('normal.png')) {
            throw "Failure summary append or attachment filtering is incorrect: $case"
        }
        $expected = switch ($case) {
            'failed-with-attachments' { 'Failed tests (1)', 'Ui.Fail <case>', 'Probe failure', 'stack-frame-6', 'ui/nested/failure-probe.json', 'ui/nested/failure-probe.png', 'windows-errors.log' }
            'passed-without-attachments' { 'No failed tests recorded in tests.trx.', 'No diagnostic attachments found.' }
            'crash-without-trx' { 'No tests.trx was produced.', 'windows-errors.log' }
            'incomplete-trx' { 'Could not parse tests.trx.', 'windows-errors.log' }
        }
        foreach ($text in $expected) {
            if (-not $summary.Contains($text)) { throw "Failure summary omitted '$text' in $case" }
        }
        if ($summary.Contains('Ui.Pass') -or $summary.Contains('stack-frame-7')) {
            throw "Failure summary included a passing test or oversized stack: $case"
        }
        Write-Output "PASS $case"
    }
    Write-Output "$($summaryCases.Count) failure summary cases passed."
}
finally {
    $env:GITHUB_STEP_SUMMARY = $savedSummary
    $resolved = (Resolve-Path -LiteralPath $root).Path
    if ([IO.Path]::GetDirectoryName($resolved) -ne $temporaryRoot) { throw 'Test cleanup escaped its temporary root.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
