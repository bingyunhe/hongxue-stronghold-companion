$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$scriptPath = Join-Path $PSScriptRoot 'Set-PortableSignatures.ps1'
$temp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\')
$root = (New-Item -ItemType Directory -Path (Join-Path $temp ('sign-test-' + [guid]::NewGuid()))).FullName
$package = Join-Path $root 'package'
$output = Join-Path $root 'output'
$stage = @{ PackageDirectory = $package; InputDirectory = $output }
$install = @{ PackageDirectory = $package; OutputDirectory = $output }
$launcher = Join-Path $package 'HongxueCompanion.exe'
$untrusted = [ComponentModel.Win32Exception]::new(0x800B0109).Message

# Only the last file varies, so failures also check that earlier files were not replaced.
function Get-AuthenticodeSignature($LiteralPath) {
    $result = @{
        Status = 'Valid'; StatusMessage = 'OK'; SignatureType = 'Authenticode'
        SignerCertificate = @{ Subject = 'test'; Issuer = 'root' }
        TimeStamperCertificate = @{ Subject = 'timestamp' }
    }
    if ($LiteralPath.EndsWith('CaptureHelper.dll')) {
        foreach ($key in $failure.Keys) { $result[$key] = $failure[$key] }
    }
    [pscustomobject]$result
}

function Assert-Rejected($pattern, $policy = 'test-signing') {
    try { & $scriptPath @install -SigningPolicy $policy 6>$null }
    catch {
        if ($_.Exception.Message -notlike $pattern) { throw }
        if ((Get-Content -LiteralPath $launcher) -ne 'original') { throw 'Partial replacement.' }
        return
    }
    throw "Expected rejection: $pattern"
}

try {
    New-Item -ItemType Directory -Path (Join-Path $package 'app') | Out-Null
    Set-Content -LiteralPath $launcher -Value 'original'
    foreach ($name in 'HongxueCompanion.exe','HongxueCompanion.dll','HongxueCompanion.Core.dll',
            'HongxueCompanion.CaptureHelper.exe','HongxueCompanion.CaptureHelper.dll','third-party.dll') {
        Set-Content -LiteralPath (Join-Path $package "app/$name") -Value 'original'
    }
    & $scriptPath @stage
    $staged = @(Get-ChildItem -LiteralPath $output -File -Recurse)
    if ($staged.Count -ne 6 -or $staged.Name -contains 'third-party.dll') { throw 'Incorrect staged files.' }
    foreach ($file in $staged) { Set-Content -LiteralPath $file.FullName -Value 'signed' }
    $helper = (Resolve-Path -LiteralPath (Join-Path $output 'app/HongxueCompanion.CaptureHelper.dll')).Path
    Remove-Item -LiteralPath $helper
    Assert-Rejected 'Unexpected SignPath output:*'
    Set-Content -LiteralPath $helper -Value 'signed'
    $extra = Join-Path $output 'extra.dll'
    Set-Content -LiteralPath $extra -Value 'extra'
    Assert-Rejected 'Unexpected SignPath output:*'
    Remove-Item -LiteralPath (Resolve-Path -LiteralPath $extra).Path

    foreach ($failure in @(@{ SignerCertificate = $null }, @{ TimeStamperCertificate = $null })) {
        Assert-Rejected 'Missing Authenticode signature or timestamp:*'
    }
    foreach ($status in 'NotSigned','HashMismatch','UnknownError','NotTrusted') {
        $failure = @{ Status = $status; StatusMessage = 'unrelated error' }
        Assert-Rejected 'Invalid signature for *'
    }
    $failure = @{ Status = 'UnknownError'; StatusMessage = $untrusted }
    Assert-Rejected 'Invalid signature for *' 'release-signing'
    & $scriptPath @install -SigningPolicy test-signing 6>$null
    $failure = @{}
    & $scriptPath @install -SigningPolicy release-signing 6>$null
    foreach ($file in Get-ChildItem -LiteralPath $package -File -Recurse) {
        $expected = if ($file.Name -eq 'third-party.dll') { 'original' } else { 'signed' }
        if ((Get-Content -LiteralPath $file.FullName) -ne $expected) { throw "Wrong content: $file" }
    }
    Write-Output 'PASS portable signing scope, exact layout, certificates, policies and replacement'
}
finally {
    $resolved = (Resolve-Path -LiteralPath $root).Path
    if ([IO.Path]::GetDirectoryName($resolved) -ne $temp) { throw 'Unsafe test cleanup path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
