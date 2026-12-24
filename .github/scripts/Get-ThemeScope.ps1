param(
    [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$Paths,
    [switch]$FullThemes
)
if ($FullThemes) { return 'full' }
foreach ($path in $Paths) {
    if ($path -like 'src/HongxueCompanion.App/Resources/Themes/*' -or
        $path -like '.github/scripts/*' -or
        $path -in @('src/HongxueCompanion.App/Resources/Styles.xaml', 'tools/gen_themes.py',
            'RELEASE_NOTES.md', 'CHANGELOG.md', 'data/update-history.json', '.github/workflows/pr-tests.yml')) {
        return 'full'
    }
}
return 'representative'
