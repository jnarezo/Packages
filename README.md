<p align="center">
  <img src="src/Packages.App/Assets/Packages.png" alt="" width="112" />
</p>

<h1 align="center">Packages</h1>

<p align="center">The missing Windows-native package manager GUI for WinGet, Scoop, and Chocolatey.</p>

<p align="center">
  <a href="https://github.com/jnarezo/WinPackages/releases">Downloads</a> |
  <a href="#build-from-source">Build from source</a> |
  <a href="#screenshots">Screenshots</a>
</p>

![Package listing showing available icon, name, package manager, and extra details](docs/screenshots/listing.png)

## Features

- 🪟 **Windows-native.** WinUI 3 app with native x64 and ARM64 binaries; install for your user without admin rights.
- 📦 **Three managers, one app.** WinGet, Scoop, and Chocolatey, together in one catalog.
- ⚡ **Quick repeat searches.** Search across managers at once; recent results are cached.
- 🔎 **Clear package details.** Search by name or ID, filter by manager, sort installed and update lists, and see provider-specific details.
- 🔄 **Easy upkeep.** Install, remove, update one package, select updates, or choose **Update All**.
- 📋 **Tasks you can follow.** See live status, cancel queued or running work, copy commands, and open logs.
- 🧰 **Flexible setup.** Manage sources and Scoop buckets, and show unmanaged programs.
- 📥 **Compact native binaries.** The unpacked app executable is about 15.6 MB (x64) or 16.1 MB (ARM64).

## Overview

Packages brings the package managers already used on Windows into a single desktop workflow. Instead of switching between separate command-line tools to find software, check what is installed, and apply updates, you can use one interface to search catalogs, review package details, queue changes, and inspect their results. The app presents WinGet, Scoop, and Chocolatey together while retaining each manager's own package identity and source information, so the same program can appear as separate entries when multiple managers provide it.

Packages is deliberately focused on Windows: one native place for these three major package managers, with a straightforward path from search through install, updates, and removal. That focus keeps the everyday workflow simple while retaining the manager, source, and version details needed to understand each package action.

The five main areas follow that workflow. **Home** reports which managers are available and offers common search shortcuts. **Discover** searches by package name or ID, filters by manager, and lets you queue an install from a result. **Installed** lists packages reported by each provider and asks you to confirm before queuing removals. **Updates** supports individual updates, selection of the displayed results, and an **Update All** action. **Tasks** shows queued, running, completed, failed, and cancelled work with command details and logs. Settings adds theme selection, manager detection, cache access, and manager-specific source controls.

The app is organized as eight production projects: a WinUI presentation layer, an application layer for catalog and operation workflows, shared Core contracts, Windows process execution, SQLite infrastructure, and three provider adapters. Catalog reads fan out across the selected managers, while package changes go through a single-reader queue so commands run serially. Provider adapters translate the common package actions into each manager's own commands and behavior; this keeps manager-specific details out of the UI while allowing each provider to handle its own package formats and source configuration.

Cache behavior and manager capabilities follow those underlying tools. Search results use a short-lived in-memory cache, update snapshots are stored in `%LOCALAPPDATA%\Packages\cache.db`, and operation logs remain in `%LOCALAPPDATA%\Packages\Logs`; the **Refresh** button bypasses cached results. Scoop searches local buckets and checks updates against their manifests, so run `scoop update` to refresh bucket data. WinGet uses the sources configured in App Installer; if a source needs initial setup or agreement acceptance, review it in a terminal. Settings can update WinGet sources and enable or disable Chocolatey sources; source changes apply to the underlying manager and invalidate its Packages cache. Chocolatey uses its standard machine-wide installation and requests elevation for package operations. Windows may also request elevation when changing WinGet or Chocolatey configuration. The application runs as a standard user, follows the system light or dark theme by default, and can be installed or run portably; the package managers and Windows App Runtime are installed separately.

## Install and run

Download the x64 or ARM64 build for your PC from [GitHub Releases](https://github.com/jnarezo/WinPackages/releases). Install the [Windows App Runtime 2.7](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads) or a compatible newer 2.x revision for that architecture. Each release format includes the Native AOT application. The runtime and any package managers are installed separately.

- **Portable ZIP**. Extract the entire archive and open `Packages.exe`.
- **MSI**. Run the unsigned Windows Installer package to install Packages under `%LOCALAPPDATA%\Programs\Packages` and add a Start menu shortcut for your account. Installing Packages does not require administrator privileges. If you installed the all-users MSI for Packages 1.0.0, uninstall it from Windows Settings before running the new MSI. Your settings are stored separately in your user profile.

## Screenshots

### Discover packages

![Packages Discover page showing search results for 7z and install buttons](docs/screenshots/discover.png)

### View installed packages

![Packages Installed page showing installed packages and remove buttons](docs/screenshots/installed.png)

### View available updates

![Packages Updates page showing packages with available updates and update buttons](docs/screenshots/updates.png)

## Build from source

Use Windows 11 with the .NET 10 SDK, a Windows SDK, and the Visual Studio C++ desktop build tools for Native AOT linking.

```sh
dotnet build Packages.slnx
dotnet test tests/Packages.Tests
dotnet run --project src/Packages.App
```

Run the optional catalog smoke tests on a machine with WinGet and Scoop's `main` bucket installed.

```sh
$env:PACKAGES_LIVE_TESTS = '1'
$env:PACKAGES_LIVE_CHOCOLATEY = '1' # Optional with Chocolatey and its community source
dotnet test tests/Packages.Tests
```

To build release artifacts locally, use the matching C++ toolchain and restore the pinned WiX build tool. Use `arm64` for ARM64.

```sh
dotnet tool restore
./scripts/Publish-Windows.ps1 -Architecture x64
./scripts/New-WindowsPackages.ps1 -Architecture x64
```

The app project owns the WinUI presentation. The application project coordinates catalog reads and operations over the interfaces in Core. The Windows platform project owns process execution, provider projects translate CLI output, and Infrastructure owns the SQLite cache.

## CI and releases

GitHub Actions runs the test suite, NuGet Audit, and the x64 Native AOT build with a dependency license inventory on pull requests to `main` and pushes to `main`.

Use Conventional Commit messages, or Conventional Commit PR titles when squash merging. A `fix:` bumps the patch version, a `feat:` bumps the minor version, and a breaking change marked with `!` or a `BREAKING CHANGE:` footer bumps the major version. Release Please opens release PRs that update the changelog and `version.txt`. After the PR is merged, the Windows release workflow runs on the exact release tag. It uploads the x64 and ARM64 ZIPs and MSIs with `SHA256SUMS.txt`.

Verify a download with `Get-FileHash <download> -Algorithm SHA256` against `SHA256SUMS.txt`. For GitHub build provenance, replace the example tag and filename with the ones you downloaded.

```sh
gh attestation verify Packages-0.1.0-win-x64.msi --repo jnarezo/WinPackages --signer-workflow jnarezo/WinPackages/.github/workflows/windows-release.yml --source-ref refs/tags/v0.1.0
```

The pipeline verifies attestations before upload for public repositories. For private or internal repositories with GitHub Enterprise Cloud attestation support, set the repository variable `ENABLE_PRIVATE_ATTESTATIONS` to `true`. The workflow always publishes checksums. Build provenance is independent of Windows installer signing.

To use the built-in token, enable **Allow GitHub Actions to create and approve pull requests** under the repository's Actions settings. GitHub may require approval to start CI on Release Please's own PRs. For automatic CI on those PRs, set the optional `RELEASE_PLEASE_TOKEN` repository secret to a token with write access to contents, issues, and pull requests.

## Contributing

Report a bug or propose a change in [GitHub Issues](https://github.com/jnarezo/WinPackages/issues). See [Build from source](#build-from-source) for the local build and test commands.

## License

Packages is [GPLv3-only](LICENSE) with a [Windows App SDK additional permission](LICENSE-EXCEPTION.md). See the [dependency review](packaging/DEPENDENCY-LICENSES.md) for the licensing inventory and distribution terms.
