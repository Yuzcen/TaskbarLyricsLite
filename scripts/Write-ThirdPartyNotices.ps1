# Emit the third-party license information for the exact Windows x64 bundle.
# This reads .deps.json from the .NET single-file manifest; it never rebuilds or modifies the EXE.
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$OutputPath,
    [string[]]$PackageRoots = @()
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($PackageRoots.Count -eq 0) {
    if ($env:NUGET_PACKAGES) { $PackageRoots = @($env:NUGET_PACKAGES) }
    else { $PackageRoots = @(Join-Path $HOME '.nuget/packages') }
}
$PackageRoots = @($PackageRoots | ForEach-Object { [IO.Path]::GetFullPath($_) })

function Read-BundleDependencies([string]$Path) {
    # .NET single-file apphost embeds a pointer to its bundle header immediately before this signature.
    $bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path).Path)
    $signature = [Convert]::FromHexString('8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae')
    $index = 0
    $marker = -1
    while ($index -lt $bytes.Length) {
        $found = [Array]::IndexOf($bytes, $signature[0], $index)
        if ($found -lt 0 -or $found + $signature.Length -gt $bytes.Length) { break }
        $same = $true
        for ($j = 1; $j -lt $signature.Length; $j++) {
            if ($bytes[$found + $j] -ne $signature[$j]) { $same = $false; break }
        }
        if ($same -and $found -ge 8) { $marker = $found; break }
        $index = $found + 1
    }
    if ($marker -lt 0) { throw 'The published EXE is not a recognized .NET single-file bundle.' }
    $header = [BitConverter]::ToInt64($bytes, $marker - 8)
    if ($header -le 0 -or $header -gt $bytes.Length - 24) { throw 'Invalid .NET bundle header location.' }
    $memory = [IO.MemoryStream]::new($bytes, $false)
    $reader = [IO.BinaryReader]::new($memory)
    try {
        $memory.Position = $header
        $major = $reader.ReadUInt32()
        $minor = $reader.ReadUInt32()
        $count = $reader.ReadInt32()
        if ($major -ne 6 -or $minor -ne 0 -or $count -le 0) {
            throw "Unsupported .NET single-file bundle format $major.$minor. Review notice generation."
        }
        $null = $reader.ReadString()
        $depsOffset = $reader.ReadInt64()
        $depsSize = $reader.ReadInt64()
        if ($depsOffset -le 0 -or $depsSize -le 0 -or $depsOffset -gt $bytes.Length - $depsSize -or $depsSize -gt [int]::MaxValue) {
            throw 'Invalid bundle dependency manifest.'
        }
        $json = [Text.Encoding]::UTF8.GetString($bytes, [int]$depsOffset, [int]$depsSize)
        return ($json | ConvertFrom-Json)
    }
    finally { $reader.Dispose(); $memory.Dispose() }
}

function Exact-Version([string[]]$Keys, [string]$Name) {
    $prefix = "$Name/"
    $found = @($Keys | Where-Object { $_.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) })
    if ($found.Count -ne 1) { throw "Expected one bundle dependency for $Name." }
    $version = $found[0].Substring($prefix.Length)
    if ($version -notmatch '^[0-9]+(?:\.[0-9]+){1,4}$') { throw "Unexpected version: $Name $version" }
    return $version
}

function Find-Package([string]$Name, [string]$Version) {
    foreach ($root in $PackageRoots) {
        $folder = Join-Path (Join-Path $root $Name.ToLowerInvariant()) $Version
        if (-not (Test-Path -LiteralPath $folder -PathType Container)) { continue }
        $spec = Join-Path $folder ($Name.ToLowerInvariant() + '.nuspec')
        if (-not (Test-Path -LiteralPath $spec -PathType Leaf)) { continue }
        [xml]$metadata = [IO.File]::ReadAllText($spec)
        if ([string]$metadata.package.metadata.id -ine $Name -or [string]$metadata.package.metadata.version -ne $Version) {
            throw "Package identity mismatch for $Name $Version"
        }
        return @{ Folder = $folder; Metadata = $metadata.package.metadata }
    }
    throw "Exact package $Name $Version is unavailable. Restore the published dependencies first."
}

function Read-Notice([string]$File) {
    if (-not (Test-Path -LiteralPath $File -PathType Leaf)) { throw "Required vendor notice is missing: $File" }
    $content = [IO.File]::ReadAllText($File)
    if ($content.Length -lt 120) { throw "Vendor notice appears incomplete: $File" }
    return $content
}

function Fetch-VendorText([string]$Uri) {
    # Only immutable tag/commit paths on the official vendor repository are constructed below.
    $temp = [IO.Path]::GetTempFileName()
    try {
        Invoke-WebRequest -Uri $Uri -OutFile $temp -TimeoutSec 30 -RetryIntervalSec 2 -MaximumRetryCount 2
        $value = Read-Notice $temp
        if ($value -match '^\s*<(?:!DOCTYPE|html)') { throw "Non-text vendor license response: $Uri" }
        return $value
    }
    finally { Remove-Item -LiteralPath $temp -Force }
}

$deps = Read-BundleDependencies $Executable
$keys = @($deps.libraries.PSObject.Properties.Name)
$known = @(
    'TaskbarLyricsLite', 'runtimepack.Microsoft.NETCore.App.Runtime.win-x64',
    'runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64', 'runtimepack.Microsoft.Windows.SDK.NET.Ref',
    'Markdig', 'Interop.UIAutomationClient', 'Microsoft.Web.WebView2',
    'Microsoft.Web.WebView2.Core', 'Microsoft.Web.WebView2.WinForms'
)
foreach ($entry in $keys) {
    if ($known -notcontains ($entry -split '/', 2)[0]) { throw "New bundled dependency requires license review: $entry" }
}
$sdkVersion = Exact-Version $keys 'runtimepack.Microsoft.Windows.SDK.NET.Ref'
$markdigVersion = Exact-Version $keys 'Markdig'
$uiaVersion = Exact-Version $keys 'Interop.UIAutomationClient'
$webVersion = Exact-Version $keys 'Microsoft.Web.WebView2'
foreach ($lib in @('Microsoft.Web.WebView2.Core', 'Microsoft.Web.WebView2.WinForms')) {
    if ((Exact-Version $keys $lib) -ne $webVersion) { throw "Mixed WebView2 versions require notice review: $lib" }
}
$sdk = Find-Package 'Microsoft.Windows.SDK.NET.Ref' $sdkVersion
$uia = Find-Package 'Interop.UIAutomationClient' $uiaVersion
$web = Find-Package 'Microsoft.Web.WebView2' $webVersion

# Microsoft Windows SDK NuGet package declares these software license terms rather than the MIT license.
# A checked-in text copy (from the official RTF at the package's license URL) keeps the terms available offline.
if ([string]$sdk.Metadata.licenseUrl -ne 'https://aka.ms/WinSDKLicenseURL') {
    throw 'Windows SDK package license URL changed. Review the current terms.'
}
$sdkTerms = Join-Path $PSScriptRoot '../licenses/Microsoft.Windows.SDK.NET.Ref-LICENSE.txt'

# WinRT.Runtime is included by the SDK. Preserve the C#/WinRT source license at its exact build commit too.
$winrt = @(Get-ChildItem -LiteralPath (Join-Path $sdk.Folder 'lib') -Recurse -File -Filter 'WinRT.Runtime.dll')
if ($winrt.Count -ne 1) { throw 'Unexpected Windows SDK WinRT.Runtime assembly layout; review license notices.' }
$winrtProduct = $winrt[0].VersionInfo.ProductVersion
if ($winrtProduct -notmatch '\+([a-fA-F0-9]{40})$') { throw 'Cannot identify the WinRT.Runtime source revision.' }
$winrtCommit = $Matches[1]
$winrtUrl = "https://raw.githubusercontent.com/microsoft/CsWinRT/$winrtCommit/LICENSE"

$selfContained = [bool]($keys -like 'runtimepack.Microsoft.NETCore.App.Runtime.win-x64/*')
if ($selfContained) {
    $coreVersion = Exact-Version $keys 'runtimepack.Microsoft.NETCore.App.Runtime.win-x64'
    $desktopVersion = Exact-Version $keys 'runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64'
    $core = Find-Package 'Microsoft.NETCore.App.Runtime.win-x64' $coreVersion
    $desktop = Find-Package 'Microsoft.WindowsDesktop.App.Runtime.win-x64' $desktopVersion
    $winformsUrl = "https://raw.githubusercontent.com/dotnet/winforms/v$desktopVersion/THIRD-PARTY-NOTICES.TXT"
    $wpfUrl = "https://raw.githubusercontent.com/dotnet/wpf/v$desktopVersion/THIRD-PARTY-NOTICES.TXT"
    $runtimeInfo = @"
  Microsoft.NETCore.App.Runtime.win-x64 $coreVersion
  Microsoft.WindowsDesktop.App.Runtime.win-x64 $desktopVersion
"@
} else {
    if ($keys -like 'runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64/*') {
        throw 'Unexpected desktop runtime without a bundled core runtime.'
    }
    $runtimeInfo = '  .NET apphost only. The .NET 10 Desktop Runtime is installed separately.'
}

$sections = [Collections.Generic.List[string]]::new()
$sections.Add(@"
TaskbarLyricsLite - bundled third-party software notices

The TaskbarLyricsLite source code is licensed separately under its own MIT LICENSE.
The following third-party components are included in the Windows x64 program.
Their original copyrights and license/redistribution conditions remain applicable; the project MIT
license does not relicense these components. Use and redistribution of them are subject to the
respective terms below. The system-installed Microsoft Edge WebView2 browser runtime itself is not
bundled; the WebView2 SDK assemblies and loader are bundled.

Exact versions read from the published .NET bundle:
$runtimeInfo
  Microsoft.Windows.SDK.NET.Ref $sdkVersion
  Markdig $markdigVersion
  Interop.UIAutomationClient $uiaVersion
  Microsoft.Web.WebView2 $webVersion
"@)
function Add-Section([string]$Title, [string]$Source, [string]$Text) {
    if ([string]::IsNullOrWhiteSpace($Text)) { throw "Empty third-party notice: $Title" }
    $sections.Add(("=" * 76) + "`n$Title`nSource: $Source`n" + ("=" * 76) + "`n`n" + $Text.TrimEnd() + "`n")
}
# Explicit, original notice and license files supplied by the exact restored NuGet packages.
if ($selfContained) {
    Add-Section "Microsoft.NETCore.App.Runtime.win-x64 $coreVersion - License" "https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.win-x64/$coreVersion (LICENSE.TXT)" (Read-Notice (Join-Path $core.Folder 'LICENSE.TXT'))
    Add-Section "Microsoft.NETCore.App.Runtime.win-x64 $coreVersion - Third-party notices" "https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.win-x64/$coreVersion (THIRD-PARTY-NOTICES.TXT)" (Read-Notice (Join-Path $core.Folder 'THIRD-PARTY-NOTICES.TXT'))
    Add-Section "Microsoft.WindowsDesktop.App.Runtime.win-x64 $desktopVersion - License" "https://www.nuget.org/packages/Microsoft.WindowsDesktop.App.Runtime.win-x64/$desktopVersion (LICENSE)" (Read-Notice (Join-Path $desktop.Folder 'LICENSE'))
    # Desktop package contains Windows Forms plus WindowsBase; preserve both vendor source notices at the runtime release tag.
    Add-Section ".NET Windows Forms $desktopVersion - Third-party notices" $winformsUrl (Fetch-VendorText $winformsUrl)
    Add-Section ".NET Windows Presentation Foundation $desktopVersion - Third-party notices (WindowsBase)" $wpfUrl (Fetch-VendorText $wpfUrl)
} else {
    Add-Section ".NET apphost - MIT License" "https://github.com/dotnet/runtime/blob/release/10.0/LICENSE.TXT" (Read-Notice (Join-Path $PSScriptRoot '../licenses/dotnet-runtime-LICENSE.txt'))
}
Add-Section "Markdig $markdigVersion - BSD-2-Clause" "https://www.nuget.org/packages/Markdig/$markdigVersion" (Read-Notice (Join-Path $PSScriptRoot "../licenses/Markdig-$markdigVersion-LICENSE.txt"))
Add-Section "Interop.UIAutomationClient $uiaVersion - License" "https://www.nuget.org/packages/Interop.UIAutomationClient/$uiaVersion (LICENSE.txt)" (Read-Notice (Join-Path $uia.Folder 'LICENSE.txt'))
Add-Section "Microsoft.Web.WebView2 SDK $webVersion - License" "https://www.nuget.org/packages/Microsoft.Web.WebView2/$webVersion (LICENSE.txt)" (Read-Notice (Join-Path $web.Folder 'LICENSE.txt'))
Add-Section "Microsoft.Web.WebView2 SDK $webVersion - Notices" "https://www.nuget.org/packages/Microsoft.Web.WebView2/$webVersion (NOTICE.txt)" (Read-Notice (Join-Path $web.Folder 'NOTICE.txt'))
$sdkSource = "https://www.nuget.org/packages/Microsoft.Windows.SDK.NET.Ref/$sdkVersion ; https://aka.ms/WinSDKLicenseURL ; https://learn.microsoft.com/en-us/legal/windows-sdk/redist"
Add-Section "Microsoft.Windows.SDK.NET.Ref $sdkVersion - Microsoft Windows SDK software license terms" $sdkSource ("Copyright (c) Microsoft Corporation. All rights reserved.`nThe Windows SDK terms apply to the unmodified Windows SDK projection and WinRT runtime distributed with the program. See the official REDIST list linked above for redistribution rights and conditions.`n`n" + (Read-Notice $sdkTerms))
$winrtLicense = Join-Path $PSScriptRoot "../licenses/CsWinRT-$winrtCommit-LICENSE.txt"
$winrtText = if (Test-Path -LiteralPath $winrtLicense) { Read-Notice $winrtLicense } else { Fetch-VendorText $winrtUrl }
Add-Section "C#/WinRT source license - WinRT.Runtime build $winrtProduct" $winrtUrl $winrtText
# Normalize only line endings for a convenient text artifact, keeping all substantive vendor text.
$payload = ($sections -join "`n`n").Replace("`r`n", "`n").Replace("`r", "`n") + "`n"
$payload = [regex]::Replace($payload, "(?m)[ \t]+$", "").TrimEnd() + "
"
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
[IO.File]::WriteAllText($destination, $payload, [Text.UTF8Encoding]::new($false))
Write-Host "Third-party notices generated for $Executable (self-contained: $selfContained)."
