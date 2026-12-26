param(
    [Parameter(Mandatory)][AllowEmptyCollection()][AllowEmptyString()][string[]]$Paths,
    [switch]$FullThemes
)

if ($FullThemes -or $Paths.Count -eq 0) { return 'dotnet' }
foreach ($path in $Paths) {
    $path = $path.Replace('\', '/')
    if ($path -eq 'tools/gen_themes.py' -or $path -match '\.(sln|csproj)$|(^|/)\.\.?(/|$)') {
        return 'dotnet'
    }
    switch -CaseSensitive -Regex ($path) {
        '^docs/.+\.md$' { break }
        '^(AGENTS|CLAUDE|CONTRIBUTING|SECURITY|CODE_OF_CONDUCT)\.md$' { break }
        '^\.github/ISSUE_TEMPLATE/.+' { break }
        '^\.github/PULL_REQUEST_TEMPLATE\.md$' { break }
        '^\.github/CODEOWNERS$' { break }
        '^data/[^/]+\.py$' { break }
        '^data/tests/.+' { break }
        '^tools/[^/]+\.(py|mjs|md)$' { break }
        default { return 'dotnet' }
    }
}
return 'non-dotnet'
