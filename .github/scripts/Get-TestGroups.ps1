$tests = 'HongxueCompanion.Tests'
$views = "$tests.Views."
$theme = "${views}ThemeAndHighlightTests."
$update = "$tests.Services.Update"

# Based on PR #59 timings. Keep the two auto-recommendation scenarios apart.
$shardA = @('A', 'E', 'P', 'U' | ForEach-Object { "FullyQualifiedName~$theme$_" })
$shardB = @('C', 'G', 'I', 'R' | ForEach-Object { "FullyQualifiedName~$theme$_" })
$funding = "${theme}AutoRecommend_FundingAcrossThemes"
$shardD = @('Skland', 'Operator' | ForEach-Object { "FullyQualifiedName~$theme$_" })
$other = ($shardA + $shardB + $shardD -replace '^FullyQualifiedName~', 'FullyQualifiedName!~') -join '&'
$public = 'Category!=LocalScreenshot'

[ordered]@{
    core = "$public&FullyQualifiedName!~$views&FullyQualifiedName!~$update"
    'ui-a' = "$public&FullyQualifiedName!=$funding&($($shardA -join '|'))"
    'ui-b' = "$public&($($shardB -join '|')|FullyQualifiedName=$funding)"
    'ui-c' = "$public&FullyQualifiedName~$views&$other"
    'ui-d' = "$public&($($shardD -join '|'))"
    update = "$public&FullyQualifiedName~$update"
}
