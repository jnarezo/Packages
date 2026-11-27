[CmdletBinding()]
param([string] $AssetsPath, [string] $OutputDirectory)

$ErrorActionPreference = 'Stop'
if (!$AssetsPath) {
    $AssetsPath = Join-Path $PSScriptRoot '../src/Packages.App/obj/project.assets.json'
}
$assets = Get-Content -LiteralPath $AssetsPath -Raw | ConvertFrom-Json
$standard = @{ 'MIT' = 'MIT.txt'; 'Apache-2.0' = 'Apache-2.0.txt' }
$sdkNames = @('Base', 'Foundation', 'InteractiveExperiences', 'Runtime', 'WinUI') |
    ForEach-Object { "Microsoft.WindowsAppSDK.$_" }

if ($OutputDirectory) {
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
}

$inventory = foreach ($entry in $assets.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'package' }) {
    $name, $version = $entry.Name -split '/', 2
    $path = $assets.packageFolders.PSObject.Properties.Name | ForEach-Object {
        Join-Path $_ $entry.Value.path
    } | Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
    if (!$path) { throw "NuGet package directory not found for $($entry.Name)." }

    $spec = Get-ChildItem -LiteralPath $path -Filter '*.nuspec' -File | Select-Object -First 1
    [xml] $xml = Get-Content -LiteralPath $spec.FullName -Raw
    $metadata = $xml.package.metadata
    $declared = [string] $metadata.license.InnerText
    $scope = 'Application dependency'
    $license = if ($sdkNames -contains $name -and $version -eq '2.7.0' -and $declared -eq 'license.txt') {
        'Microsoft Windows App SDK terms'
    } elseif ($name -eq 'Microsoft.Web.WebView2' -and $version -eq '1.0.3719.77' -and $declared -eq 'LICENSE.txt') {
        'BSD-3-Clause (NuGet license file)'
    } elseif ($name -in 'Microsoft.Windows.SDK.BuildTools', 'Microsoft.Windows.SDK.BuildTools.MSIX') {
        $scope = 'Build only'
        'Microsoft Windows SDK tools terms'
    } elseif ($standard.ContainsKey($declared)) {
        if ($name -in 'Microsoft.DotNet.ILCompiler', 'Microsoft.NET.ILLink.Tasks') { $scope = 'Build only' }
        $declared
    } else {
        throw "Unreviewed license for $($entry.Name): '$declared'."
    }

    if ($OutputDirectory -and $scope -ne 'Build only') {
        $destination = Join-Path $OutputDirectory "$name-$version"
        New-Item -ItemType Directory -Path $destination -Force | Out-Null
        if ($metadata.license.type -eq 'file') {
            Copy-Item -LiteralPath (Join-Path $path $declared) -Destination $destination
        } elseif ($standard.ContainsKey($declared)) {
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot "../packaging/licenses/$($standard[$declared])") -Destination $destination
        }
        Get-ChildItem -LiteralPath $path -File | Where-Object Name -Match 'license|notice|copying' |
            Copy-Item -Destination $destination
    }

    $repository = $metadata.repository
    $source = if ($repository.url -and $repository.commit) {
        "$(([string]$repository.url).TrimEnd('/') -replace '\.git$')/tree/$($repository.commit)"
    } else {
        [string] $repository.url
    }
    [pscustomobject]@{ Package = $name; Version = $version; License = $license; Scope = $scope; Source = $source }
}
if ($OutputDirectory) {
    $inventory | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'NuGet-packages.json') -Encoding utf8
}
$inventory
