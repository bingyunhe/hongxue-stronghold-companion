$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
$root = Join-Path $temporaryRoot ('parallel-tests-' + [Guid]::NewGuid().ToString('N'))
$savedSummary = $env:GITHUB_STEP_SUMMARY
$env:GITHUB_STEP_SUMMARY = $null
New-Item -ItemType Directory -Path $root | Out-Null
try {
    $filters = & "$PSScriptRoot/Get-TestGroups.ps1"
    $workflow = Get-Content -LiteralPath "$PSScriptRoot/../workflows/pr-tests.yml" -Raw
    $matrix = [regex]::Match($workflow, '(?m)^\s+group: \[(.+)\]').Groups[1].Value
    if ($matrix -cne ($filters.Keys -join ', ')) { throw 'The PR matrix and test filters differ.' }
    $cases = @('valid', 'truncated-names', 'unicode-display', 'missing', 'duplicate', 'unexpected', 'failed', 'empty-group', 'skipped-group', 'missing-trx', 'empty-discovery')
    foreach ($case in $cases) {
        $folder = Join-Path $root $case
        New-Item -ItemType Directory -Path $folder | Out-Null
        $expected = @('Core.Pass', 'Core.Skip', 'Ui.A', 'Ui.B', 'Ui.C', 'Ui.D', 'Ui.E', 'Update.Pass')
        $groups = [ordered]@{
            core = @(@{Name='Core.Pass'; Outcome='Passed'}, @{Name='Core.Skip'; Outcome='NotExecuted'})
            'ui-a' = @(@{Name='Ui.A'; Outcome='Passed'})
            'ui-b' = @(@{Name='Ui.B'; Outcome='Passed'})
            'ui-c' = @(@{Name='Ui.C'; Outcome='Passed'})
            'ui-d' = @(@{Name='Ui.D'; Outcome='Passed'})
            'ui-e' = @(@{Name='Ui.E'; Outcome='Passed'})
            update = @(@{Name='Update.Pass'; Outcome='Passed'})
        }
        switch ($case) {
            'truncated-names' { $expected += 'Core.Pass'; $groups.core += @{Name='Core.Pass'; Outcome='Passed'} }
            'unicode-display' { $expected[0] = 'Core.🎆'; $groups.core[0].Name = 'Core.\ud83c\udf86' }
            'missing' { $expected += 'Missing.Pass' }
            'duplicate' { $groups['ui-b'] += @{Name='Ui.A'; Outcome='Passed'} }
            'unexpected' { $groups['ui-c'] += @{Name='Unexpected.Pass'; Outcome='Passed'} }
            'failed' { $groups['ui-a'][0].Outcome = 'Failed' }
            'empty-group' { $groups['ui-b'] = @() }
            'skipped-group' { $groups['ui-c'][0].Outcome = 'NotExecuted' }
            'empty-discovery' { $expected = @() }
        }
        [IO.File]::WriteAllLines((Join-Path $folder 'expected-tests.txt'), [string[]]$expected)
        foreach ($group in $groups.Keys) {
            $groupFolder = Join-Path $folder $group
            New-Item -ItemType Directory -Path $groupFolder | Out-Null
            if ($case -eq 'missing-trx' -and $group -eq 'update') { continue }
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
            if ($report.Executed -ne (8 + $extra) -or $report.Passed -ne (7 + $extra) -or $report.Skipped -ne 1 -or $report.Failed -ne 0) {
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
            & "$PSScriptRoot/Write-TestFailureSummary.ps1" -Group ui-e -ResultsDirectory $folder
            $env:GITHUB_STEP_SUMMARY = $null
        } else {
            & "$PSScriptRoot/Write-TestFailureSummary.ps1" -Group core -ResultsDirectory $folder -StepSummaryPath $stepSummary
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
