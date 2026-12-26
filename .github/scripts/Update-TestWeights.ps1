param(
    [Parameter(Mandatory)][string]$ResultsDirectory,
    [string]$OutputPath = "$PSScriptRoot/test-weights.json",
    [switch]$MergeExisting
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot/Get-TestGroups.ps1"

$samples = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
foreach ($file in Get-ChildItem -LiteralPath $ResultsDirectory -Recurse -File -Filter tests.trx) {
    [xml]$trx = Get-Content -LiteralPath $file.FullName -Raw
    foreach ($result in $trx.TestRun.Results.UnitTestResult) {
        if ($result.outcome -cne 'Passed') { continue }
        $key = Get-TestWeightKey (ConvertFrom-TestDisplayName $result.testName)
        $duration = [TimeSpan]::Parse($result.duration, [Globalization.CultureInfo]::InvariantCulture)
        if (!$samples.ContainsKey($key)) { $samples[$key] = @{ Ticks = 0L; Count = 0 } }
        $samples[$key].Ticks += $duration.Ticks
        $samples[$key].Count++
    }
}
if (!$samples.Count) { throw "No passing tests in $ResultsDirectory" }

$weights = [Collections.Generic.SortedDictionary[string, decimal]]::new([StringComparer]::Ordinal)
if ($MergeExisting) {
    $previous = Get-Content -LiteralPath $OutputPath -Raw | ConvertFrom-Json -AsHashtable
    foreach ($key in $previous.Keys) {
        # A class-level weight no longer applies after splitting by method.
        if ($key -cnotin $splitClasses) { $weights[$key] = $previous[$key] }
    }
}
foreach ($key in $samples.Keys) {
    $sample = $samples[$key]
    $weights[$key] = [Math]::Round([decimal]$sample.Ticks / [TimeSpan]::TicksPerSecond / $sample.Count, 4)
}
$json = ($weights | ConvertTo-Json).Replace("`r`n", "`n")
Set-Content -LiteralPath $OutputPath -Value "$json`n" -NoNewline -Encoding utf8NoBOM
