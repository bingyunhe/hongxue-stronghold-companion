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
    if ($testGroupNames.Count -ne 8 -or $matrix -cne ($testGroupNames -join ', ')) { throw 'Expected eight matching PR shards.' }
    $modeScript = "$PSScriptRoot/Get-CiMode.ps1"
    $allowed = @('docs/开发者文档.md', 'docs/sub/guide.md', 'AGENTS.md', 'CLAUDE.md', 'CONTRIBUTING.md',
        'SECURITY.md', 'CODE_OF_CONDUCT.md', '.github/ISSUE_TEMPLATE/bug.yml', '.github/PULL_REQUEST_TEMPLATE.md',
        '.github/CODEOWNERS', 'data/generate.py', 'data/tests/sub/fixture.json', 'tools/helper.py',
        'tools/helper.mjs', 'tools/helper.md', 'docs\guide.md')
    if ((& $modeScript -Paths $allowed) -cne 'non-dotnet') { throw 'Expected the allowlisted fast path.' }
    if ((& $modeScript -Paths @()) -cne 'dotnet' -or (& $modeScript -Paths $allowed -FullThemes) -cne 'dotnet') {
        throw 'Empty changes and full-themes must run .NET tests.'
    }
    foreach ($path in @('README.md', 'CHANGELOG.md', 'RELEASE_NOTES.md', 'tools/gen_themes.py', 'tools\gen_themes.py',
        'src/App.cs', 'src/docs/a.md', 'data/a.json', 'data/icons/a.png', 'data/template/a.py', 'data/model/a.onnx',
        'data/maa_resource/a.json', '.github/workflows/pr-tests.yml', '.github/scripts/a.py', 'App.sln', 'App.csproj',
        'data/tests/App.csproj', '.github/ISSUE_TEMPLATE/App.sln', 'tools/sub/a.py', 'tools/a.ps1', 'docs/a.xaml',
        'docs/../README.md', 'docs/a.md.bak', 'unknown', '')) {
        if ((& $modeScript -Paths $path) -cne 'dotnet' -or (& $modeScript -Paths ($allowed + $path)) -cne 'dotnet') {
            throw "Expected .NET tests for '$path', alone and in mixed changes."
        }
    }
    Write-Output 'PASS strict CI mode allowlist, mixed paths and overrides'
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
    if ($plan.Count -ne $testGroupNames.Count -or $plan['shard-3'].Terms[0] -cne 'FullyQualifiedName~Tests.Terminal.' -or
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
    $enemy = 'HongxueCompanion.Tests.Services.RoundEnemyTests'
    if ($enemy -cnotin $splitClasses) { throw 'RoundEnemyTests must be split by method.' }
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

    $weightRoot = Join-Path $root 'weights'
    $nested = [IO.Directory]::CreateDirectory((Join-Path $weightRoot 'nested')).FullName
    $outputPath = Join-Path $weightRoot 'weights.json'
    @"
<TestRun><Results>
  <UnitTestResult testName="Tests.Z.One" outcome="Passed" duration="00:00:01" />
  <UnitTestResult testName="$enemy.Foo(x: \ud83c\udf86)" outcome="Passed" duration="00:00:00.12345" />
  <UnitTestResult testName="$enemy.FooBar" outcome="Passed" duration="00:00:04" />
  <UnitTestResult testName="$enemy.Foo" outcome="Failed" duration="00:00:30" />
</Results></TestRun>
"@ | Set-Content -LiteralPath (Join-Path $weightRoot 'tests.trx')
    @"
<TestRun><Results>
  <UnitTestResult testName="Tests.Z.Two" outcome="Passed" duration="00:00:02" />
  <UnitTestResult testName="Tests.Z.Two" outcome="Passed" duration="00:00:03" />
  <UnitTestResult testName="$enemy.Foo(x: 🎆)" outcome="Passed" duration="00:00:00.12347" />
  <UnitTestResult testName="Tests.Skip.One" outcome="NotExecuted" />
</Results></TestRun>
"@ | Set-Content -LiteralPath (Join-Path $nested 'tests.trx')
    $update = "$PSScriptRoot/Update-TestWeights.ps1"
    & $update -ResultsDirectory $weightRoot -OutputPath $outputPath
    $raw = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($outputPath))
    $weights = $raw | ConvertFrom-Json -AsHashtable
    if ((ConvertFrom-TestDisplayName '\ud83c\udf86') -cne '🎆' -or
        ($weights.Keys -join ',') -cne "$enemy.Foo,$enemy.FooBar,Tests.Z" -or
        $weights["$enemy.Foo"] -ne 0.1235 -or $weights["$enemy.FooBar"] -ne 4 -or $weights['Tests.Z'] -ne 2 -or
        $raw[0] -ne '{' -or $raw.Contains([char]13) -or $raw[-1] -ne [char]10) {
        throw 'Incorrect TRX weight aggregation, key order or encoding.'
    }
    '{"Tests.Old":5,"Tests.Z":9}' | Set-Content -LiteralPath $outputPath
    & $update -ResultsDirectory $weightRoot -OutputPath $outputPath -MergeExisting
    $weights = Get-Content -LiteralPath $outputPath -Raw | ConvertFrom-Json -AsHashtable
    if ($weights.Count -ne 4 -or $weights['Tests.Old'] -ne 5 -or $weights['Tests.Z'] -ne 2) {
        throw 'Weights should retain only unmeasured prior values.'
    }
    Write-Output 'PASS TRX weights, method and class means, Unicode, ordering and merge'

    . "$PSScriptRoot/Resolve-TestGroupArtifacts.ps1"
    $ids = 1..$testGroupNames.Count
    function Copy-TestJobs($Jobs, $Attempt) {
        foreach ($original in $Jobs) {
            $copy = $original.Clone()
            $copy.run_attempt = $Attempt
            $copy
        }
    }
    $firstJobs = foreach ($n in $ids) {
        @{ name = "Public tests ($($testGroupNames[$n-1]))"; id = 100000000000L + $n; run_attempt = 1
           status = 'completed'; conclusion = 'success' }
    }
    $firstArtifacts = foreach ($n in $ids) {
        @{ name = "test-results-1-$($testGroupNames[$n-1])"; id = $n; expired = $false }
    }
    $selectionCases = @('first', 'partial', 'summary-only', 'double-digits', 'carried', 'failed', 'cancelled',
        'shard-7', 'copied-jobs', 'three-attempts', 'full-rerun', 'missing-original', 'missing-id', 'zero-id', 'negative-id', 'string-id', 'fractional-id',
        'skipped', 'unfinished', 'unknown', 'invalid-attempt', 'duplicate-job', 'missing-job', 'duplicate-artifact', 'missing-artifact', 'missing-artifact-id', 'expired')
    foreach ($case in $selectionCases) {
        $secondJobs = Copy-TestJobs $firstJobs 2
        $latest = $secondJobs[2]
        $latest.id = 203
        $byAttempt = @{ 1 = $firstJobs; 2 = $secondJobs }
        $newArtifact = @{ name = 'test-results-2-shard-3'; id = 23; expired = $false }
        $packages = $firstArtifacts + $newArtifact
        $current = 2
        $expectedIds = $ids.Clone()
        $expectedIds[2] = 23
        $errorPattern = $null
        switch ($case) {
            'first' { $current = 1; $expectedIds = $ids }
            'summary-only' { $byAttempt[2] += @{ name = 'Windows .NET tests'; id = 299 }; $latest.id = $firstJobs[2].id; $expectedIds = $ids }
            'double-digits' {
                $current = 10
                $byAttempt[10] = Copy-TestJobs $secondJobs 10
                $byAttempt[10][2].id = 1003
                $packages += @{ name = 'test-results-10-shard-3'; id = 103; expired = $false }
                $expectedIds[2] = 103
            }
            'carried' { $secondJobs[0].run_attempt = 1; $byAttempt[2] += @{ name = 'Public tests (shard-3) extra'; id = 209; run_attempt = 2 } }
            { $_ -in 'shard-7','copied-jobs','missing-original' } {
                $latest.id = $firstJobs[2].id
                $secondJobs[6].id = 207
                $packages = $firstArtifacts + @{ name = 'test-results-2-shard-7'; id = 27; expired = $false }
                $expectedIds = $ids.Clone()
                $expectedIds[6] = 27
                if ($case -eq 'copied-jobs') {
                    $byAttempt[1] = foreach ($n in $ids) {
                        $old = $firstJobs[$n-1].Clone()
                        $old.runner_id = $n
                        $old.started_at = '2026-12-29T01:27:20Z'
                        $old.completed_at = '2026-12-29T01:32:17Z'
                        $secondJobs[$n-1] = $old.Clone()
                        $secondJobs[$n-1].run_attempt = 2
                        $secondJobs[$n-1].id = 200 + $n
                        $old
                    }
                    $secondJobs[6].started_at = '2026-12-29T01:45:21Z'
                    $secondJobs[6].completed_at = '2026-12-29T01:48:44Z'
                }
                if ($case -eq 'missing-original') {
                    $packages = $packages[1..8] + @{ name = 'test-results-2-shard-1'; id = 21; expired = $false }
                    $errorPattern = 'test-results-1-shard-1, found 0'
                }
            }
            'three-attempts' {
                $current = 3
                $byAttempt[3] = Copy-TestJobs $secondJobs 3
                $byAttempt[3][6].id = 307
                $packages += @{ name = 'test-results-3-shard-7'; id = 37; expired = $false }
                $expectedIds[6] = 37
            }
            'full-rerun' {
                $packages = $firstArtifacts.Clone()
                foreach ($n in $ids) {
                    $secondJobs[$n-1].id = 200 + $n
                    $packages += @{ name = "test-results-2-shard-$n"; id = 20 + $n; expired = $false }
                    $expectedIds[$n-1] = 20 + $n
                }
            }
            'missing-id' { $latest.Remove('id'); $errorPattern = 'Invalid job ID for shard-3' }
            'zero-id' { $latest.id = 0; $errorPattern = 'Invalid job ID for shard-3' }
            'negative-id' { $latest.id = -1; $errorPattern = 'Invalid job ID for shard-3' }
            'string-id' { $latest.id = '203'; $errorPattern = 'Invalid job ID for shard-3' }
            'fractional-id' { $latest.id = 2.5; $errorPattern = 'Invalid job ID for shard-3' }
            'failed' { $latest.conclusion = 'failure'; $errorPattern = 'Invalid shard-3 attempt 2' }
            'cancelled' { $latest.conclusion = 'cancelled'; $errorPattern = 'Invalid shard-3 attempt 2' }
            'skipped' { $latest.conclusion = 'skipped'; $errorPattern = 'Invalid shard-3 attempt 2' }
            'unfinished' { $latest.status = 'in_progress'; $errorPattern = 'Invalid shard-3 attempt 2' }
            'unknown' { $latest.conclusion = $null; $errorPattern = 'Invalid shard-3 attempt 2' }
            'invalid-attempt' { $latest.run_attempt = $null; $errorPattern = 'Invalid run_attempt for shard-3' }
            'duplicate-job' { $byAttempt[2] += $latest; $errorPattern = 'Duplicate jobs for shard-3' }
            'missing-job' { $byAttempt[2] = $secondJobs[0..($secondJobs.Count-2)]; $errorPattern = "Missing jobs for $($testGroupNames[-1])" }
            'duplicate-artifact' { $packages += $newArtifact; $errorPattern = 'test-results-2-shard-3, found 2' }
            'missing-artifact' { $packages = $firstArtifacts; $errorPattern = 'test-results-2-shard-3, found 0' }
            'missing-artifact-id' { $newArtifact.id = $null; $errorPattern = 'Missing artifact ID for test-results-2-shard-3' }
            'expired' { $newArtifact.expired = $true; $errorPattern = 'Expired .*test-results-2-shard-3' }
        }
        try {
            $selection = Resolve-TestGroupArtifactSelection $testGroupNames $current {
                param($number)
                if ($byAttempt.ContainsKey($number)) { $byAttempt[$number] }
            } { $packages }
        }
        catch {
            if (!$errorPattern -or $_.Exception.Message -notmatch $errorPattern) { throw }
            continue
        }
        if ($errorPattern -or ($selection.ArtifactId -join ',') -cne ($expectedIds -join ',')) { throw "Wrong artifact selection: $case" }
    }
    Write-Output "$($selectionCases.Count) artifact selection cases passed."

    & {
        $LASTEXITCODE = 0
        function gh {
            if (($args -join ' ') -cne 'api --paginate --slurp mock/jobs?per_page=100') { throw 'Missing pagination' }
            ConvertTo-Json -Depth 5 -InputObject @(@{ jobs = $firstJobs[0..2] }, @{ jobs = $firstJobs[3..($firstJobs.Count-1)] })
        }
        $requests = [Collections.Generic.List[int]]::new()
        $selection = Resolve-TestGroupArtifactSelection $testGroupNames 1 {
            param($number)
            $requests.Add($number)
            Get-TestRunItems mock/jobs jobs
        } { $firstArtifacts }
        if (($requests -join ',') -cne '1') { throw 'Expected one request for the first attempt' }
        if (($selection.ArtifactId -join ',') -cne ($ids -join ',')) { throw 'Missing paginated results' }
    }
    Write-Output 'PASS paginated job selection and early stop'

    $savedTemp, $savedTmp, $savedUi = $env:TEMP, $env:TMP, $env:ASPASSISTANT_TEST_RESULTS_DIR
    try {
        & {
            function dotnet {
                if ($args[0] -eq 'build') { return }
                if ($args -contains '--list-tests') { return '    HongxueCompanion.Tests.Probe.Stream' }
                # Use a real native exit code and both output streams through Tee-Object.
                & (Get-Process -Id $PID).Path -NoProfile -Command "Write-Output 'progress'; [Console]::Error.WriteLine('diagnostic'); exit $code"
            }
            foreach ($code in 17, 0) {
                $folder = Join-Path $root "stream-$code"
                $lines = [Collections.Generic.List[string]]::new()
                try {
                    & "$PSScriptRoot/Invoke-TestGroup.ps1" -Group shard-3 -ThemeScope full -ResultsDirectory $folder |
                        ForEach-Object { $lines.Add([string]$_) }
                    if ($code) { throw 'Native failure was not propagated' }
                }
                catch { if (!$code -or $_.Exception.Message -cne "Test group failed: shard-3 ($code)") { throw } }
                $timing = Get-Content -Raw -LiteralPath (Join-Path $folder 'execution-times.json') | ConvertFrom-Json
                $log = Get-Content -Raw -LiteralPath (Join-Path $folder 'tests.log')
                if ($timing.ExitCode -ne $code -or $timing.DiscoverySeconds -lt 0 -or $timing.TestSeconds -le 0 -or
                    !$lines.Contains('progress') -or !$log.Contains('progress') -or !$log.Contains('diagnostic')) {
                    throw "Incomplete stream or timing evidence for exit $code"
                }
            }
        }
    }
    finally {
        $env:TEMP, $env:TMP, $env:ASPASSISTANT_TEST_RESULTS_DIR = $savedTemp, $savedTmp, $savedUi
    }
    Write-Output 'PASS streaming logs, timing evidence and native exit codes'

    $cases = @('valid', 'truncated-names', 'unicode-display', 'missing', 'duplicate', 'unexpected', 'failed', 'empty-group', 'skipped-group', 'missing-trx', 'empty-discovery')
    foreach ($case in $cases) {
        $folder = Join-Path $root $case
        New-Item -ItemType Directory -Path $folder | Out-Null
        $groups = [ordered]@{}
        foreach ($group in $testGroupNames) {
            $groups[$group] = @(@{Name="Core.Pass$($groups.Count)"; Outcome='Passed'})
        }
        $groups['shard-1'] += @{Name='Core.Skip'; Outcome='NotExecuted'}
        $expected = @($groups.Values | ForEach-Object { $_.Name })
        switch ($case) {
            'truncated-names' { $expected += 'Core.Pass0'; $groups['shard-1'] += @{Name='Core.Pass0'; Outcome='Passed'} }
            'unicode-display' { $expected[0] = 'Core.🎆'; $groups['shard-1'][0].Name = 'Core.\ud83c\udf86' }
            'missing' { $expected += 'Missing.Pass' }
            'duplicate' { $groups['shard-3'] += $groups['shard-2'][0] }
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
            if ($case -eq 'missing-trx' -and $group -eq $testGroupNames[-1]) { continue }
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
            $passed = $testGroupNames.Count + [int]($case -eq 'truncated-names')
            if (($report.Groups.Group -join ',') -cne ($testGroupNames -join ',') -or
                $report.Executed -ne ($passed + 1) -or $report.Passed -ne $passed -or $report.Skipped -ne 1 -or $report.Failed -ne 0) {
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
