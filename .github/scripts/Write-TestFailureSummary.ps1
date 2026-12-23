param(
    [Parameter(Mandatory)][ValidateSet('core', 'ui-a', 'ui-b', 'ui-c', 'ui-d', 'ui-e', 'update')][string]$Group,
    [Parameter(Mandatory)][string]$ResultsDirectory,
    [string]$StepSummaryPath = $env:GITHUB_STEP_SUMMARY
)
$ErrorActionPreference = 'Stop'
$ResultsDirectory = [IO.Directory]::CreateDirectory($ResultsDirectory).FullName
$lines = @(
    "## Test failure summary ($Group)"
    ''
)
$trxPath = Join-Path $ResultsDirectory 'tests.trx'
if (Test-Path -LiteralPath $trxPath -PathType Leaf) {
    try {
        $trx = [xml]::new()
        $trx.Load($trxPath)
        $failed = @($trx.SelectNodes("//*[local-name()='UnitTestResult' and @outcome='Failed']"))
        if ($failed.Count -eq 0) {
            $lines += 'No failed tests recorded in tests.trx.'
        } else {
            $lines += "### Failed tests ($($failed.Count))"
            foreach ($test in $failed) {
                $lines += '', "    $($test.GetAttribute('testName'))"
                $details = $test.Output.ErrorInfo
                $lines += @($details.Message -split '\r?\n' | Select-Object -First 8 | ForEach-Object { "    $_" })
                $lines += @($details.StackTrace -split '\r?\n' | Select-Object -First 6 | ForEach-Object { "    $_" })
            }
        }
    } catch [System.Xml.XmlException] {
        $lines += 'Could not parse tests.trx.'
    }
} else {
    $lines += 'No tests.trx was produced.'
}

$ui = Join-Path $ResultsDirectory 'ui'
$attachments = @(
    if (Test-Path -LiteralPath $ui -PathType Container) {
        Get-ChildItem -LiteralPath $ui -Recurse -File |
            Where-Object { $_.Name -like 'failure-*.json' -or $_.Name -like 'failure-*.png' } |
            Sort-Object FullName |
            ForEach-Object { [IO.Path]::GetRelativePath($ResultsDirectory, $_.FullName).Replace('\', '/') }
    }
    if (Test-Path -LiteralPath (Join-Path $ResultsDirectory 'windows-errors.log') -PathType Leaf) {
        'windows-errors.log'
    }
)
if ($attachments.Count -eq 0) {
    $lines += '', 'No diagnostic attachments found.'
} else {
    $lines += '', '### Diagnostic attachments', ''
    $lines += @($attachments | ForEach-Object { "    $_" })
}
$lines | Set-Content -LiteralPath (Join-Path $ResultsDirectory 'failure-summary.md') -Encoding utf8
if ($StepSummaryPath) {
    @('') + $lines | Add-Content -LiteralPath $StepSummaryPath -Encoding utf8
}
