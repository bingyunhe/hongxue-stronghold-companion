param([string]$ResultsDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Test-SameJobExecution($Job, $Prior) {
    if ($Job.id -eq $Prior.id) { return $true }
    # GitHub may copy a successful job under a new ID and run_attempt.
    # Require the same runner and the complete execution interval in that case.
    foreach ($field in 'runner_id', 'started_at', 'completed_at') {
        if (!$Job.PSObject.Properties[$field] -or !$Prior.PSObject.Properties[$field] -or
            !$Job.$field -or $Job.$field -ne $Prior.$field) { return $false }
    }
    return $true
}

function Resolve-TestGroupArtifactSelection {
    param(
        [Parameter(Mandatory)][string[]]$TestGroupNames,
        [Parameter(Mandatory)][int]$CurrentAttempt,
        [Parameter(Mandatory)][scriptblock]$GetJobs,
        [Parameter(Mandatory)][scriptblock]$GetArtifacts
    )

    $jobs = @(& $GetJobs $CurrentAttempt)
    $currentJobs = @{}
    $selected = @{}
    foreach ($group in $TestGroupNames) {
        $executions = @($jobs | Where-Object { [string]::Equals($_.name, "Public tests ($group)", [StringComparison]::Ordinal) })
        if (!$executions.Count) { throw "Missing jobs for $group in attempt $CurrentAttempt" }
        if ($executions.Count -ne 1) { throw "Duplicate jobs for $group in attempt $CurrentAttempt" }
        $job = [pscustomobject]$executions[0]
        if ($job.status -cne 'completed' -or $job.conclusion -cne 'success') {
            throw "Invalid $group attempt $CurrentAttempt ($($job.status), $($job.conclusion))"
        }
        if ($job.run_attempt -isnot [int] -and $job.run_attempt -isnot [long]) { throw "Invalid run_attempt for $group" }
        if (!$job.PSObject.Properties['id'] -or ($job.id -isnot [int] -and $job.id -isnot [long]) -or $job.id -le 0) {
            throw "Invalid job ID for $group"
        }
        $currentJobs[$group] = $job
        $selected[$group] = $CurrentAttempt
    }

    for ($attempt = 1; $attempt -lt $CurrentAttempt; $attempt++) {
        $earlier = @(& $GetJobs $attempt)
        foreach ($group in $TestGroupNames) {
            if ($selected[$group] -ne $CurrentAttempt) { continue }
            $job = $currentJobs[$group]
            foreach ($entry in $earlier) {
                if (![string]::Equals($entry.name, $job.name, [StringComparison]::Ordinal)) { continue }
                $prior = [pscustomobject]$entry
                if (!(Test-SameJobExecution $job $prior)) { continue }
                if ($prior.status -cne 'completed' -or $prior.conclusion -cne 'success') {
                    throw "Invalid $group attempt $attempt ($($prior.status), $($prior.conclusion))"
                }
                $selected[$group] = $attempt
                break
            }
        }
        if ($CurrentAttempt -notin $selected.Values) { break }
    }

    $artifacts = @(& $GetArtifacts)
    foreach ($group in $TestGroupNames) {
        $name = "test-results-$($selected[$group])-$group"
        $items = @($artifacts | Where-Object { [string]::Equals($_.name, $name, [StringComparison]::Ordinal) })
        if ($items.Count -ne 1) { throw "Expected one artifact $name, found $($items.Count)" }
        $item = $items[0]
        if ($item.expired -isnot [bool] -or $item.expired) { throw "Expired or invalid artifact $name" }
        if (!$item.id) { throw "Missing artifact ID for $name" }
        [pscustomobject]@{ Group = $group; Attempt = $selected[$group]; Name = $name; ArtifactId = $item.id }
    }
}

function Get-TestRunItems {
    param([string]$Endpoint, [string]$Property)

    $json = gh api --paginate --slurp "${Endpoint}?per_page=100"
    if ($LASTEXITCODE -ne 0) { throw "Cannot list $Endpoint" }
    foreach ($page in ($json | ConvertFrom-Json)) { $page.$Property }
}

if ($MyInvocation.InvocationName -eq '.') { return }
if (!$ResultsDirectory -or !$env:GITHUB_REPOSITORY -or !$env:GITHUB_RUN_ID) { throw 'Missing results path or workflow run.' }
. "$PSScriptRoot/Get-TestGroups.ps1"
$run = "repos/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID"
$selection = Resolve-TestGroupArtifactSelection -TestGroupNames $testGroupNames -CurrentAttempt $env:GITHUB_RUN_ATTEMPT -GetJobs {
    param($number)
    Get-TestRunItems "$run/attempts/$number/jobs" jobs
} -GetArtifacts { Get-TestRunItems "$run/artifacts" artifacts }

@('| Group | Attempt | Artifact ID |', '|---|---:|---:|') +
    @($selection | ForEach-Object { "| $($_.Group) | $($_.Attempt) | $($_.ArtifactId) |" }) + '' |
    Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY
foreach ($item in $selection) {
    $folder = Join-Path $ResultsDirectory $item.Group
    New-Item -ItemType Directory -Path $folder | Out-Null
    gh run download $env:GITHUB_RUN_ID --repo $env:GITHUB_REPOSITORY --name $item.Name --dir $folder
    if ($LASTEXITCODE -ne 0) { throw "Cannot download $($item.Name)" }
}
