# Dependency license review

The source code of Packages is GPLv3-only with the Windows App SDK additional permission in `LICENSE-EXCEPTION.md`. The permission addresses linking to Microsoft's separately licensed components. It does not change Microsoft's terms or grant additional rights in those components.

| Dependency | License and distribution |
| --- | --- |
| CommunityToolkit.Mvvm, Microsoft.Data.Sqlite.Core | MIT. The published payload includes the licenses and any notices found in the NuGet packages. |
| .NET Native AOT runtime | MIT. The runtime code is linked into the executable. The runtime pack's third-party notices are included. The AOT compiler and linker are build tools. |
| SQLitePCLRaw.core and SQLitePCLRaw.provider.winsqlite3 | Apache-2.0, which is compatible with GPLv3. The SQLite implementation used by Packages is the Windows system DLL `winsqlite3.dll`. |
| WebView2 SDK | The NuGet package's license file is BSD-3-Clause. The payload includes the applicable license and notice files. Packages does not ship the WebView2 browser runtime. |
| Windows App SDK (Base, Foundation, InteractiveExperiences, Runtime, WinUI) | The SDK's Microsoft license permits redistributing files placed alongside the application by the NuGet package, subject to its distribution requirements. The release is framework-dependent. End users obtain the Windows App Runtime separately from Microsoft. The Microsoft terms remain applicable to the SDK files carried in the payload. |
| Windows SDK, WiX, xUnit and the test SDK | Build or test tooling. WiX creates the MSI, which runs using the Windows Installer service. |
| Legacy Windows App SDK bundle (1.6.250108002) | Required in the restore graph by CommunityToolkit.WinUI.Controls.SettingsControls. The app excludes all its assets, and the license check verifies that NuGet resolved only placeholders for the bundle. |
| WinGet, Scoop and Chocolatey | Packages invokes independently installed programs. The distribution does not contain any of these package managers or the software they install. |

Run `./scripts/Get-PackageLicenses.ps1` after restoring the app to inspect its resolved direct and transitive NuGet packages. The publishing script includes a versioned inventory, upstream source references from package metadata, and license and notice files. Unreviewed license declarations stop the build. GitHub releases provide the exact Packages source and build scripts through the tagged source archive.

Before merging a NuGet dependency change, run `dotnet restore src/Packages.App -r win-x64` followed by `./scripts/Get-PackageLicenses.ps1`. Repeat for `win-arm64` when the change can affect its dependencies. Review new license declarations and whether the package contributes assets, then update the inventory rules and this document in the same PR if needed.

The Windows App SDK terms include conditions for redistributors and end users. Review section 3 of the license shipped in the NuGet package before public distribution. For GPL compatibility and additional permissions, see the [GNU license FAQ](https://www.gnu.org/licenses/gpl-faq.html) and the [GPLv3 guide](https://www.gnu.org/licenses/quick-guide-gplv3.html).
