param(
    [Parameter(Mandatory)][string]$Group,
    [Parameter(Mandatory)][ValidateSet('full', 'representative')][string]$ThemeScope,
    [Parameter(Mandatory)][string]$ResultsDirectory
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
Set-StrictMode -Version Latest
$clock = [Diagnostics.Stopwatch]::StartNew()
function Write-Stage {
    param([string]$Message)
    Write-Output ("[{0:O} +{1:F3}s] {2} {3}" -f [DateTime]::UtcNow, $clock.Elapsed.TotalSeconds, $Group, $Message)
}
. "$PSScriptRoot/Get-TestGroups.ps1"
if ($Group -notin $testGroupNames) { throw "Unknown test group: $Group" }
$baseFilter = Get-TestBaseFilter $ThemeScope
$repo = Split-Path (Split-Path $PSScriptRoot)
$project = Join-Path $repo 'src/HongxueCompanion.Tests/HongxueCompanion.Tests.csproj'
New-Item -ItemType Directory -Path (Join-Path $ResultsDirectory 'temp') -Force | Out-Null
$env:TEMP = $env:TMP = Join-Path $ResultsDirectory 'temp'
$env:ASPASSISTANT_TEST_RESULTS_DIR = Join-Path $ResultsDirectory 'ui'

$sha = git -C $repo rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve tested commit.' }
Write-Stage 'Build started'
$stage = [Diagnostics.Stopwatch]::StartNew()
dotnet build $project -c Release
if ($LASTEXITCODE -ne 0) { Write-Stage "Build exited $LASTEXITCODE"; throw 'Test build failed.' }
$buildSeconds = $stage.Elapsed.TotalSeconds
Write-Stage 'Build completed, discovery started'
$stage.Restart()
$discovery = dotnet test $project -c Release --no-build --list-tests --filter $baseFilter
if ($LASTEXITCODE -ne 0) { Write-Stage "Discovery exited $LASTEXITCODE"; throw 'Public test discovery failed.' }
$discovery | Set-Content -LiteralPath (Join-Path $ResultsDirectory 'discovery.log') -Encoding utf8
$names = @($discovery | Where-Object { $_ -match '^\s+HongxueCompanion\.Tests\.' } | ForEach-Object { $_.Trim() })
if ($names.Count -eq 0) { throw 'No public tests were discovered.' }
$names | Set-Content -LiteralPath (Join-Path $ResultsDirectory 'expected-tests.txt') -Encoding utf8
$discoverySeconds = $stage.Elapsed.TotalSeconds
Write-Stage "Discovery completed ($($names.Count) cases)"

$groups = Get-TestGroups -Names $names -BaseFilter $baseFilter
if (!$groups.Contains($Group)) { Write-Output "No keys assigned to $Group."; return }
$shard = $groups[$Group]
Write-Output "$ThemeScope $Group - $($shard.Count) cases, estimated load $($shard.Seconds)s"
Write-Stage 'Tests started'
$stage.Restart()
dotnet test $project -c Release --no-build --filter $shard.Filter --logger 'trx;LogFileName=tests.trx' --logger 'console;verbosity=normal' --results-directory $ResultsDirectory 2>&1 |
    Tee-Object -FilePath (Join-Path $ResultsDirectory 'tests.log')
$exitCode = $LASTEXITCODE
$testSeconds = $stage.Elapsed.TotalSeconds
Write-Stage "Tests exited $exitCode"
[pscustomobject]@{
    Group = $Group; ThemeScope = $ThemeScope; Sha = $sha; ExitCode = $exitCode
    BuildSeconds = $buildSeconds; DiscoverySeconds = $discoverySeconds
    TestSeconds = $testSeconds; TotalSeconds = $clock.Elapsed.TotalSeconds
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $ResultsDirectory 'execution-times.json') -Encoding utf8
if ($exitCode -ne 0) { throw "Test group failed: $Group ($exitCode)" }
