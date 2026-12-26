$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$saved = @{}
foreach ($name in @('GITHUB_REPOSITORY', 'GITHUB_SHA', 'GITHUB_OUTPUT', 'RUNNER_TEMP', 'GH_TOKEN')) {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name)
}
$temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
$root = Join-Path $temporaryRoot ('reuse-tests-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null

$mockResponses = @{}
# Mock only the network boundary; execute the production resolver unchanged.
function Invoke-RestMethod {
    param($Uri, $Headers)
    if ($mockResponses.rejectNetwork) { throw 'Rejected candidates must never query the API.' }
    if ($mockResponses.networkFailure) { throw 'Simulated API failure' }
    if ($Uri -match '/workflows/pr-tests.yml/runs\?') {
        if ($Uri -notmatch "[?]head_sha=$($mockResponses.testedSha)&") { throw "Unexpected evidence SHA: $Uri" }
        return @{ workflow_runs = $mockResponses.runs }
    }
    if ($Uri -match '/attempts/2/jobs\?') { return @{ jobs = $mockResponses.jobs } }
    if ($Uri -match '/runs/100/artifacts\?') { return @{ artifacts = $mockResponses.artifacts } }
    throw "Unexpected API request: $Uri"
}
function Invoke-WebRequest {
    param($Uri, $Headers, $OutFile)
    if ($Uri -notmatch '/artifacts/200/zip$') { throw "Unexpected artifact request: $Uri" }
    Copy-Item -LiteralPath (Join-Path $root 'proof.zip') -Destination $OutFile
}

try {
    $repo = Join-Path $root 'repository'
    git init --quiet $repo
    if ($LASTEXITCODE) { throw 'Cannot create the Git test repository.' }
    $emptyTree = git -C $repo write-tree
    'different merge contents' | Set-Content -LiteralPath (Join-Path $repo 'change.txt')
    git -C $repo add -- change.txt
    $changedTree = git -C $repo write-tree
    $git = @('-C', $repo, '-c', 'user.name=Evidence test', '-c', 'user.email=evidence@example.invalid', '-c', 'commit.gpgsign=false')
    $parent = git @git commit-tree $emptyTree -m base
    $head = git @git commit-tree $changedTree -p $parent -m PR
    $sameTreeMerge = git @git commit-tree $changedTree -p $parent -p $head -m merge
    $differentTreeMerge = git @git commit-tree $emptyTree -p $parent -p $head -m resolved
    if ($LASTEXITCODE) { throw 'Cannot create the Git test commits.' }

    $env:GITHUB_REPOSITORY = 'example/project'
    $env:RUNNER_TEMP = $root
    $env:GH_TOKEN = 'offline-test'
    $cases = @('direct-sha', 'same-tree-merge', 'different-tree-merge', 'wrong-parent', 'non-merge',
        'no-run', 'latest-failed', 'running', 'wrong-head', 'wrong-workflow',
        'wrong-event', 'job-failed', 'no-artifact', 'expired', 'old-attempt-artifact',
        'wrong-sha', 'wrong-repository', 'wrong-run', 'wrong-attempt', 'wrong-suite',
        'non-dotnet', 'representative', 'old-dotnet-suite', 'wrong-os', 'invalid-json', 'invalid-zip', 'network-error')
    foreach ($case in $cases) {
        $env:GITHUB_SHA = $head
        $arguments = @{}
        switch ($case) {
            'same-tree-merge' { $env:GITHUB_SHA = $sameTreeMerge; $arguments.CandidateTestSha = $head }
            'different-tree-merge' { $env:GITHUB_SHA = $differentTreeMerge; $arguments.CandidateTestSha = $head }
            'wrong-parent' { $env:GITHUB_SHA = $sameTreeMerge; $arguments.CandidateTestSha = $parent }
            'non-merge' { $arguments.CandidateTestSha = $parent }
        }
        $mockResponses.rejectNetwork = $case -in @('different-tree-merge', 'wrong-parent', 'non-merge')
        $mockResponses.networkFailure = $false
        $mockResponses.testedSha = $head
        $run = @{ id = 100; run_attempt = 2; head_sha = $head;
            path = '.github/workflows/pr-tests.yml'; event = 'pull_request'; status = 'completed'; conclusion = 'success' }
        $mockResponses.runs = @($run)
        $mockResponses.jobs = @(@{ name = 'Windows .NET tests'; conclusion = 'success' })
        $mockResponses.artifacts = @(@{ id = 200; name = 'verified-tests-2'; expired = $false; size_in_bytes = 500 })
        $proof = @{ schema = 1; repository = $env:GITHUB_REPOSITORY; sha = $head;
            runId = '100'; runAttempt = 2; suite = 'public-windows-dotnet-python-v2'; runnerOS = 'Windows' }
        switch ($case) {
            'no-run' { $mockResponses.runs = @() }
            'latest-failed' { $run.conclusion = 'failure'; $older = $run.Clone(); $older.id = 99; $older.conclusion = 'success'; $mockResponses.runs += $older }
            'running' { $run.status = 'in_progress' }
            'wrong-head' { $run.head_sha = 'b' * 40 }
            'wrong-workflow' { $run.path = '.github/workflows/other.yml' }
            'wrong-event' { $run.event = 'push' }
            'job-failed' { $mockResponses.jobs[0].conclusion = 'failure' }
            'no-artifact' { $mockResponses.artifacts = @() }
            'expired' { $mockResponses.artifacts[0].expired = $true }
            'old-attempt-artifact' { $mockResponses.artifacts[0].name = 'verified-tests-1' }
            'wrong-sha' { $proof.sha = 'b' * 40 }
            'wrong-repository' { $proof.repository = 'example/other' }
            'wrong-run' { $proof.runId = '99' }
            'wrong-attempt' { $proof.runAttempt = 1 }
            'wrong-suite' { $proof.suite = 'other-suite' }
            'non-dotnet' { $proof.suite = 'public-windows-dotnet-python-v2-non-dotnet' }
            'representative' { $proof.suite = 'public-windows-dotnet-python-v2-representative' }
            'old-dotnet-suite' { $proof.suite = 'public-windows-dotnet-v1' }
            'wrong-os' { $proof.runnerOS = 'Linux' }
            'network-error' { $mockResponses.networkFailure = $true }
        }
        $zipPath = Join-Path $root 'proof.zip'
        $zip = [IO.Compression.ZipArchive]::new([IO.File]::Open($zipPath, [IO.FileMode]::Create), [IO.Compression.ZipArchiveMode]::Create)
        try {
            $writer = [IO.StreamWriter]::new($zip.CreateEntry('result.json').Open())
            try {
                if ($case -eq 'invalid-json') { $writer.Write('{broken') }
                else { $writer.Write(($proof | ConvertTo-Json)) }
            }
            finally { $writer.Dispose() }
        }
        finally { $zip.Dispose() }
        if ($case -eq 'invalid-zip') { 'broken archive' | Set-Content -LiteralPath $zipPath }
        $env:GITHUB_OUTPUT = Join-Path $root "$case-output.txt"
        $failed = $false
        Push-Location -LiteralPath $repo
        try { & "$PSScriptRoot/Resolve-ReleaseTestReuse.ps1" @arguments | Out-Null }
        catch {
            if ($case -notin @('invalid-json', 'invalid-zip', 'network-error')) { throw }
            $failed = $true
        }
        finally { Pop-Location }
        $output = @(Get-Content -LiteralPath $env:GITHUB_OUTPUT)
        $actualReuse = -not $failed -and $output[-1] -eq 'reuse=true'
        if ($actualReuse -ne ($case -in @('direct-sha', 'same-tree-merge'))) { throw "Incorrect reuse decision: $case (failed=$failed)" }
        if ($output[0] -ne 'reuse=false') { throw "Missing fallback output: $case" }
        if ($failed -ne ($case -in @('invalid-json', 'invalid-zip', 'network-error'))) { throw "Unexpected resolver error state: $case" }
        Write-Output "PASS $case"
    }
    Write-Output "$($cases.Count) test-reuse cases passed."
}
finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    $resolved = (Resolve-Path -LiteralPath $root).Path
    if ([IO.Path]::GetDirectoryName($resolved) -ne $temporaryRoot) { throw 'Test cleanup escaped its temporary root.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
