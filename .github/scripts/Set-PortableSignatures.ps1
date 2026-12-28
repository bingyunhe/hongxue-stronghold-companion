[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory, ParameterSetName='Stage')][string]$InputDirectory,
    [Parameter(Mandatory, ParameterSetName='Install')][string]$OutputDirectory,
    [Parameter(Mandatory, ParameterSetName='Install')][ValidateSet('test-signing', 'release-signing')][string]$SigningPolicy
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$files = @(
    'HongxueCompanion.exe'
    'app/HongxueCompanion.exe'
    'app/HongxueCompanion.dll'
    'app/HongxueCompanion.Core.dll'
    'app/HongxueCompanion.CaptureHelper.exe'
    'app/HongxueCompanion.CaptureHelper.dll'
)
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
if ($PSCmdlet.ParameterSetName -eq 'Stage') {
    $inputRoot = (New-Item -ItemType Directory -Path $InputDirectory).FullName
    New-Item -ItemType Directory -Path (Join-Path $inputRoot 'app') | Out-Null
    foreach ($file in $files) {
        Copy-Item -LiteralPath (Join-Path $package $file) -Destination (Join-Path $inputRoot $file)
    }
    return
}

$outputRoot = (Resolve-Path -LiteralPath $OutputDirectory).Path
$actual = @(Get-ChildItem -LiteralPath $outputRoot -Recurse -Force | ForEach-Object {
    if ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link: $($_.Name)" }
    [IO.Path]::GetRelativePath($outputRoot, $_.FullName).Replace('\', '/')
})
$difference = Compare-Object -ReferenceObject ($files + 'app') -DifferenceObject $actual -CaseSensitive
if ($difference) { throw "Unexpected SignPath output: $($difference.InputObject -join ', ')" }

# CERT_E_UNTRUSTEDROOT is localized by Windows. Do not allow unrelated UnknownError failures.
$untrustedRoot = [ComponentModel.Win32Exception]::new(0x800B0109).Message
foreach ($file in $files) {
    $signature = Get-AuthenticodeSignature -LiteralPath (Join-Path $outputRoot $file)
    $cert = $signature.SignerCertificate
    $timestamp = $signature.TimeStamperCertificate
    Write-Host "$file Status=$($signature.Status) Subject=$(${cert}?.Subject) Issuer=$(${cert}?.Issuer) TimeStamperCertificate=$(${timestamp}?.Subject)"
    if (!$cert -or !$timestamp -or $signature.SignatureType -ne 'Authenticode') {
        throw "Missing Authenticode signature or timestamp: $file"
    }
    if ($signature.Status -eq 'Valid') { continue }
    if ($SigningPolicy -eq 'test-signing' -and $signature.Status -in @('UnknownError', 'NotTrusted') -and
        $signature.StatusMessage -eq $untrustedRoot) {
        Write-Host "Test certificate root is not trusted: $file"
        continue
    }
    throw "Invalid signature for $file ($($signature.Status)): $($signature.StatusMessage)"
}

foreach ($file in $files) {
    $target = (Resolve-Path -LiteralPath (Join-Path $package $file)).Path
    Copy-Item -LiteralPath (Join-Path $outputRoot $file) -Destination $target -Force
}
