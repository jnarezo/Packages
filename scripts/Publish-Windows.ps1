[CmdletBinding()]
param([ValidateSet('x64', 'arm64')] [string] $Architecture = 'x64')

$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $folder = "artifacts/publish/$Architecture"
    dotnet publish src/Packages.App -c Release -r "win-$Architecture" --self-contained true `
        -p:WindowsAppSDKSelfContained=false -o $folder
    if ($LASTEXITCODE -ne 0) { throw "Native AOT publish failed with exit code $LASTEXITCODE." }

    foreach ($file in 'Packages.exe', 'Packages.pri', 'App.xbf', 'MainWindow.xbf') {
        if (!(Test-Path -LiteralPath (Join-Path $folder $file) -PathType Leaf)) {
            throw "Missing $file in the $Architecture build."
        }
    }
    Copy-Item -LiteralPath LICENSE, LICENSE-EXCEPTION.md, packaging/Runtime.txt -Destination $folder
    & "$PSScriptRoot/Get-PackageLicenses.ps1" -OutputDirectory "$folder/Licenses" | Format-Table -AutoSize
} finally {
    Pop-Location
}
