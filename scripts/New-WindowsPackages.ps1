[CmdletBinding()]
param(
    [ValidateSet('x64', 'arm64')] [string] $Architecture = 'x64',
    [ValidateSet('Zip', 'Msi')] [string[]] $Formats = @('Zip', 'Msi')
)

$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $version = (Get-Content version.txt -Raw).Trim()
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'A stable three-part release version is required.' }

    $payload = (Resolve-Path -LiteralPath "artifacts/publish/$Architecture").Path
    $output = (New-Item -ItemType Directory -Path artifacts/release -Force).FullName
    $name = "Packages-$version-win-$Architecture"
    $executable = Join-Path $payload 'Packages.exe'
    $expectedMachine = if ($Architecture -eq 'arm64') { 0xAA64 } else { 0x8664 }
    $reader = [System.IO.BinaryReader]::new([System.IO.File]::OpenRead($executable))
    try {
        $reader.BaseStream.Position = 0x3C
        $reader.BaseStream.Position = $reader.ReadUInt32()
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne $expectedMachine) {
            throw "Packages.exe does not match the $Architecture release architecture."
        }
    } finally {
        $reader.Dispose()
    }

    if ($env:GITHUB_REPOSITORY) {
        @"
Packages $version corresponding source and build scripts:
https://github.com/$env:GITHUB_REPOSITORY/archive/refs/tags/v$version.zip

See Licenses/NuGet-packages.json for upstream dependency sources.
"@ | Set-Content -LiteralPath (Join-Path $payload 'Source.txt') -Encoding utf8
    }

    if ($Formats -contains 'Zip') {
        $files = Get-ChildItem -LiteralPath $payload | Where-Object Extension -NE '.pdb'
        Compress-Archive -LiteralPath $files.FullName -DestinationPath (Join-Path $output "$name-portable.zip") -Force
    }

    if ($Formats -contains 'Msi') {
        $major, $minor, $patch = $version.Split('.') | ForEach-Object { [int] $_ }
        if ($major -gt 255 -or $minor -gt 255 -or $patch -gt 65535) {
            throw 'Windows Installer version limits are 255.255.65535.'
        }

        dotnet wix build packaging/Packages.wxs -arch $Architecture -pdbtype none `
            -d "AppVersion=$version" -d "PayloadDir=$payload" -o (Join-Path $output "$name.msi")
        if ($LASTEXITCODE -ne 0) { throw 'WiX could not build the MSI. Run dotnet tool restore to install the pinned compiler.' }
    }
} finally {
    Pop-Location
}
