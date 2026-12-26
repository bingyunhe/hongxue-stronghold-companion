param([string]$ResultsDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Resolve-TestGroupArtifactSelection {
    param(
        [Parameter(Mandatory)][string[]]$TestGroupNames,
        [Parameter(Mandatory)][int]$CurrentAttempt,
        [Parameter(Mandatory)][scriptblock]$GetJobs,
        [Parameter(Mandatory)][scriptblock]$GetArtifacts
    )

    $selected = @{}
    for ($attempt = $CurrentAttempt; $attempt -ge 1 -and $selected.Count -lt $TestGroupNames.Count; $attempt--) {
        $jobs = @(& $GetJobs $attempt)
        foreach ($group in $TestGroupNames) {
            if ($selected.ContainsKey($group)) { continue }
            # An attempt can include jobs carried forward from an earlier execution.
            $executions = @($jobs | Where-Object {
                if (![string]::Equals($_.name, "Public tests ($group)", [StringComparison]::Ordinal)) { return $false }
                if ($_.run_attempt -isnot [int] -and $_.run_attempt -isnot [long]) { throw "Invalid run_attempt for $group" }
                $_.run_attempt -eq $attempt
            })
            if (!$executions.Count) { continue }
            if ($executions.Count -ne 1) { throw "Duplicate jobs for $group in attempt $attempt" }
            $job = $executions[0]
            if ($job.status -cne 'completed' -or $job.conclusion -cne 'success') {
                throw "Invalid $group attempt $attempt ($($job.status), $($job.conclusion))"
            }
            $selected[$group] = $attempt
        }
    }
    $missing = @($TestGroupNames | Where-Object { !$selected.ContainsKey($_) })
    if ($missing.Count) { throw "Missing jobs for $($missing -join ', ')" }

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
