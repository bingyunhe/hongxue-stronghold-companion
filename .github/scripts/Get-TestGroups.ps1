$tests = 'HongxueCompanion.Tests'
$views = "$tests.Views."
$theme = "${views}ThemeAndHighlightTests."
$update = "$tests.Services.Update"
# Shop recognition cases share the shorter update runner to balance core wall time.
$shop = "$tests.Services.Shop"

# Based on PR #59 timings. Keep the two auto-recommendation scenarios apart.
$shardA = @('A', 'E', 'P', 'U' | ForEach-Object { "FullyQualifiedName~$theme$_" })
$shardB = @('C', 'G', 'I', 'R' | ForEach-Object { "FullyQualifiedName~$theme$_" })
$funding = "${theme}AutoRecommend_FundingAcrossThemes"
$shardD = @('Skland', 'Operator' | ForEach-Object { "FullyQualifiedName~$theme$_" })
$other = ($shardA + $shardB + $shardD -replace '^FullyQualifiedName~', 'FullyQualifiedName!~') -join '&'
$public = 'Category!=LocalScreenshot'

[ordered]@{
    core = "$public&FullyQualifiedName!~$views&FullyQualifiedName!~$update&FullyQualifiedName!~$shop"
    'ui-a' = "$public&FullyQualifiedName!=$funding&($($shardA -join '|'))"
    'ui-b' = "$public&($($shardB -join '|')|FullyQualifiedName=$funding)"
    'ui-c' = "$public&FullyQualifiedName~${views}Skland&$other"
    'ui-d' = "$public&($($shardD -join '|'))"
    'ui-e' = "$public&FullyQualifiedName~$views&FullyQualifiedName!~${views}Skland&$other"
    update = "$public&(FullyQualifiedName~$update|FullyQualifiedName~$shop)"
}
