#requires -Version 7.4
# Default: verify metadata and the text attachments. Use -FullReplay on Windows x64
# to download the ZIPs, run CaptureHelper and optionally replay -PreviousVersion.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [ValidatePattern('^(?:\d+\.\d+\.\d+)?$')][string]$PreviousVersion = '',
    [ValidatePattern('^[\w.-]+/[\w.-]+$')][string]$Repo = 'bingyunhe/hongxue-stronghold-companion',
    [string]$Proxy,
    [string]$TempRoot = "$env:SystemDrive\temp\hx-verify",
    [switch]$FullReplay
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Get-VerifiedRelease([string]$Number, [string]$Directory, [switch]$BaseOnly) {
    $tag = "v$Number"
    $folder = "hongxue-stronghold-companion-$tag-win-x64"
    $package = "$folder.zip"
    $metadata = gh release view $tag --repo $Repo --json tagName,isDraft,isPrerelease,assets,body
    if ($LASTEXITCODE) { throw "Cannot read $tag release metadata." }
    $release = $metadata | ConvertFrom-Json
    if ($release.tagName -cne $tag -or $release.isDraft -or $release.isPrerelease) {
        throw "Expected a stable release for $tag."
    }

    $names = @('SHA256SUMS.txt')
    $zips = @($package)
    if (!$BaseOnly) {
        $names += 'PACKAGE-MANIFEST.txt'
        if ('file-manifest.json' -cin $release.assets.name) { $names += 'file-manifest.json' }
        $pattern = '^delta-v\d+\.\d+\.\d+-to-' + [regex]::Escape($tag) + '\.zip$'
        $deltas = @($release.assets.name | Where-Object { $_ -cmatch $pattern })
        $zips += $deltas
        if ($deltas.Count -gt 3 -or $release.assets.Count -ne $names.Count + $zips.Count) {
            throw "Unexpected attachments for $tag."
        }
        if ($PreviousVersion -and "delta-v$PreviousVersion-to-$tag.zip" -cnotin $deltas) {
            throw "Missing delta v$PreviousVersion -> $tag."
        }
    }
    [IO.Directory]::CreateDirectory($Directory) | Out-Null
    $options = @{}
    if ($Proxy) { $options.Proxy = $Proxy }
    $assets = @{}
    foreach ($name in $names + $zips) {
        $matchesByName = @($release.assets | Where-Object name -CEQ $name)
        if ($matchesByName.Count -ne 1 -or $matchesByName[0].size -le 0) {
            throw "Expected one non-empty $name for $tag."
        }
        $asset = $matchesByName[0]
        $assets[$name] = $asset
        if (!$FullReplay -and $name -cin $zips) { continue }
        Write-Host "Downloading $name"
        Invoke-WebRequest -Uri $asset.url -OutFile "$Directory/$name" -ProgressAction SilentlyContinue @options
        $file = Get-Item -LiteralPath "$Directory/$name"
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        if ($file.Length -ne $asset.size -or $asset.digest -ne "sha256:$hash") {
            throw "GitHub size or SHA256 mismatch: $name"
        }
        Write-Host "PASS $name ($($file.Length) bytes) SHA256 $hash"
    }

    $sums = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($line in Get-Content -LiteralPath "$Directory/SHA256SUMS.txt") {
        if ($line -cnotmatch '^([a-fA-F0-9]{64})  ([\w.-]+\.zip|file-manifest\.json)$' -or $sums.ContainsKey($Matches[2])) {
            throw "Invalid checksum list for $tag."
        }
        $sums[$Matches[2]] = $Matches[1]
    }
    $checked = $zips
    if ('file-manifest.json' -cin $names) { $checked += 'file-manifest.json' }
    if (!$BaseOnly -and $sums.Count -ne $checked.Count) { throw "Unexpected checksum count for $tag." }
    foreach ($name in $checked) {
        if (!$sums.ContainsKey($name) -or $assets[$name].digest -ne "sha256:$($sums[$name])") {
            throw "SHA256SUMS mismatch: $name"
        }
        Write-Host "PASS GitHub digest vs SHA256SUMS: $name ($($assets[$name].size) bytes)"
    }
    if (!$BaseOnly) {
        $manifest = Get-Content -LiteralPath "$Directory/PACKAGE-MANIFEST.txt" | Where-Object { $_.Contains(':') } | Out-String | ConvertFrom-StringData -Delimiter ':'
        # release.yml prints rounded MiB. Check exact bytes against the response headers in lightweight mode.
        $size = $assets[$package].size
        if ($manifest.tag -cne $tag -or $manifest.folder -cne $folder -or
            $manifest.zip -cne "$package ($([math]::Round($size / 1MB, 2)) MiB)" -or
            $manifest.SHA256 -ne $sums[$package] -or $manifest.FileVersion -cne "$Number.0" -or
            $manifest.entries -notmatch '^[1-9][0-9]*$') {
            throw "Package manifest mismatch for $tag."
        }
        Write-Host "PASS manifest for $tag ($($manifest.entries) entries)"
        if ('file-manifest.json' -cin $names) {
            $index = Get-Content -LiteralPath "$Directory/file-manifest.json" -Raw | ConvertFrom-Json
            if ($index.Format -ne 1 -or $index.PackageName -cne $package -or $index.PackageSize -ne $size -or
                $index.PackageSha256 -ne $sums[$package] -or $index.RootPrefix -cne "$folder/" -or
                $index.Files.Count -ne [int]$manifest.entries) {
                throw "File manifest mismatch for $tag."
            }
        }
    }
    if (!$FullReplay) {
        $head = Invoke-WebRequest -Method Head -Uri $assets[$package].url -ProgressAction SilentlyContinue @options
        if ([long]$head.Headers['Content-Length'][0] -ne $size) { throw "Content-Length mismatch: $package" }
        Write-Host "PASS HEAD $package ($size bytes)"
        $history = "$PSScriptRoot/../../data/update-history.json"
        if (Test-Path -LiteralPath $history -PathType Leaf) {
            $latest = (Get-Content -LiteralPath $history -Raw | ConvertFrom-Json)[0]
            if ($latest.Version -ceq $tag) {
                if ($latest.Content.Replace("`r",'').Trim() -cne $release.body.Replace("`r",'').Trim()) {
                    throw "Repository update history differs from the GitHub release for $tag."
                }
                Write-Host "PASS repository and GitHub notes for $tag"
            }
        }
        return
    }
    $expanded = Join-Path $Directory 'unzipped'
    [IO.Compression.ZipFile]::ExtractToDirectory("$Directory/$package", $expanded)
    $root = Join-Path $expanded $folder
    if (@(Get-ChildItem -LiteralPath $expanded -Force).Count -ne 1 -or ![IO.Directory]::Exists($root)) {
        throw "Invalid ZIP root for $package."
    }
    if ($BaseOnly) { return $root }

    $count = @(Get-ChildItem -LiteralPath $root -File -Recurse -Force).Count
    $product = (Get-Item -LiteralPath "$root/app/HongxueCompanion.exe").VersionInfo
    if ([int]$manifest.entries -ne $count -or
        $manifest.FileVersion -ne $product.FileVersion -or $manifest.ProductVersion -ne $product.ProductVersion) {
        throw "Package manifest mismatch for $tag."
    }
    $latest = (Get-Content -LiteralPath "$root/app/data/update-history.json" -Raw | ConvertFrom-Json)[0]
    if ($latest.Version -cne $tag -or $latest.Content.Replace("`r",'').Trim() -cne $release.body.Replace("`r",'').Trim()) {
        throw "Packaged update history differs from the GitHub release for $tag."
    }
    Write-Host "PASS manifest, $count files, product $($product.ProductVersion), packaged and GitHub notes"
    return $root
}

function Test-CaptureHelper([string]$Root) {
    $app = Join-Path $Root 'app'
    foreach ($suffix in 'exe','dll','deps.json','runtimeconfig.json') {
        if (![IO.File]::Exists("$app/HongxueCompanion.CaptureHelper.$suffix")) { throw "Missing CaptureHelper.$suffix" }
    }
    if (Test-Path -LiteralPath "$app/capture-helper") { throw 'Unexpected legacy capture-helper directory.' }
    $check = Start-Process -FilePath "$app/HongxueCompanion.CaptureHelper.exe" -WorkingDirectory $app -ArgumentList '--self-check' -WindowStyle Hidden -PassThru -Wait -Environment @{
        DOTNET_ROOT = $null
        'DOTNET_ROOT(x86)' = $null
        DOTNET_ROOT_X64 = $null
        DOTNET_MULTILEVEL_LOOKUP = '0'
        ASPASSISTANT_SETTINGS_DIR = "$work/settings"
    }
    if ($check.ExitCode -ne 0) { throw "CaptureHelper self-check failed: $($check.ExitCode)" }
    Write-Host "PASS $(Split-Path $Root -Leaf) CaptureHelper layout and isolated --self-check (exit 0)"
}

function Test-Delta([string]$Installed, [string]$Target) {
    # Compile the same implementation used by the desktop updater with its implicit usings.
    $source = Get-Content -LiteralPath "$PSScriptRoot/../../src/HongxueCompanion.Core/Services/UpdateDelta.cs" -Raw
    Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Threading;
$source
public static class ReleaseReplay
{
    public static void Restore(string zip, string installed, string output, string from, string to) =>
        DeltaInstaller.Restore(zip, installed, output, from, to, CancellationToken.None);
}
"@
    $restored = Join-Path $work 'replay'
    $delta = "$work/current/delta-v$PreviousVersion-to-v$Version.zip"
    [HongxueCompanion.Core.Services.ReleaseReplay]::Restore($delta, $Installed, $restored, $PreviousVersion, $Version)
    $files = @(Get-ChildItem -LiteralPath $Target -Recurse -Force -File)
    if (@(Get-ChildItem -LiteralPath $restored -Recurse -Force -File).Count -ne $files.Count) {
        throw 'Replayed file count mismatch.'
    }
    foreach ($file in $files) {
        $name = [IO.Path]::GetRelativePath($Target, $file.FullName)
        if ((Get-FileHash -LiteralPath "$restored/$name").Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
            throw "Replay SHA256 mismatch: $name"
        }
    }
    Write-Host "PASS v$PreviousVersion -> v$Version SHA256 matched for all $($files.Count) files"
    Test-CaptureHelper $restored
}

$parent = [IO.Directory]::CreateDirectory($TempRoot).FullName
$work = (New-Item -ItemType Directory -Path (Join-Path $parent ([IO.Path]::GetRandomFileName()))).FullName
$saved = @{}
try {
    if ($Proxy) {
        foreach ($key in 'HTTP_PROXY','HTTPS_PROXY','ALL_PROXY','NO_PROXY') {
            $saved[$key] = [Environment]::GetEnvironmentVariable($key)
            [Environment]::SetEnvironmentVariable($key, $(if ($key -ne 'NO_PROXY') { $Proxy }))
        }
    }
    $target = Get-VerifiedRelease $Version "$work/current"
    if ($FullReplay) {
        Test-CaptureHelper $target
        if ($PreviousVersion) {
            $installed = Get-VerifiedRelease $PreviousVersion "$work/base" -BaseOnly
            Test-Delta $installed $target
        }
    }
}
finally {
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key]) }
    $resolved = (Resolve-Path -LiteralPath $work).Path
    if ($resolved -ne $work -or [IO.Path]::GetDirectoryName($resolved) -ne $parent) {
        throw "Refusing to clean unexpected path: $resolved"
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
    Write-Host "Cleaned $resolved"
}
Write-Output "PASS $Repo v$Version release verification"
