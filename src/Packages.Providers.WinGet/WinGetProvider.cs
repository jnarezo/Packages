using System.Globalization;
using System.Text.RegularExpressions;
using Packages.Core;
using Packages.Platform.Windows;

namespace Packages.Providers.WinGet;

public sealed partial class WinGetProvider(ProcessRunner runner) : IPackageSourceProvider
{
    private const int NoMatches = unchecked((int)0x8A150014);

    public string Id => "WinGet";
    private static string? Executable => ProcessRunner.FindOnPath("winget.exe");

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Executable is not null);

    public async Task<IReadOnlyList<Package>> ReadAsync(Catalog catalog, string query, CancellationToken cancellationToken)
    {
        var file = Executable ?? throw new InvalidOperationException("WinGet is unavailable.");
        string[] args = catalog switch
        {
            Catalog.Discover => ["search", "--query", query, "--count", "75", "--disable-interactivity"],
            Catalog.Updates => ["list", "--upgrade-available", "--disable-interactivity"],
            _ => ["list", "--disable-interactivity"]
        };

        var result = await runner.QueryAsync(new(file, args), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode == NoMatches)
            return [];
        if (result.ExitCode != 0)
            throw new InvalidOperationException(result.Diagnostics);
        return ParseTable(result.Output, catalog);
    }

    public Command CreateOperation(PackageAction action, Package package)
    {
        if (!package.CanManage || !IsFullIdentifier(package.Id))
            throw new ArgumentException("WinGet did not return a usable package ID.", nameof(package));

        var args = new List<string>
        {
            action switch { PackageAction.Install => "install", PackageAction.Update => "upgrade", _ => "uninstall" },
            "--id", package.Id, "--exact", "--disable-interactivity"
        };
        if (IsFullIdentifier(package.Source))
            args.AddRange(["--source", package.Source]);
        if (action != PackageAction.Uninstall)
            args.Add("--accept-package-agreements");
        if (action == PackageAction.Install)
        {
            if (package.RequestedVersion is { } version && IsFullIdentifier(version))
                args.AddRange(["--version", version]);
            if (package.RequestedArchitecture is "x64" or "x86" or "arm64" or "arm")
                args.AddRange(["--architecture", package.RequestedArchitecture]);
            if (package.RequestedScope is "user" or "machine")
                args.AddRange(["--scope", package.RequestedScope]);
        }
        args.Add("--accept-source-agreements");
        return new(Executable ?? throw new InvalidOperationException("WinGet is unavailable."), args);
    }

    public static IReadOnlyList<Package> ParseTable(string output, Catalog catalog)
    {
        var lines = TerminalEscape().Replace(output, "").Split('\n').Select(line => line.TrimEnd()).ToArray();
        var separator = Array.FindIndex(lines, line => line.Length >= 8 && line.All(ch => ch == '-'));
        if (separator <= 0)
        {
            if (string.IsNullOrWhiteSpace(output) ||
                output.Contains("No installed package found", StringComparison.OrdinalIgnoreCase) ||
                output.Contains("No applicable upgrade found", StringComparison.OrdinalIgnoreCase))
                return [];
            throw new FormatException("WinGet returned an unrecognized table. " + output.Trim());
        }

        var headings = lines[separator - 1];
        var columns = EnglishHeaderColumn().Matches(headings);
        if (columns.Count < 3 || columns[0].Index != 0)
            columns = HeaderColumn().Matches(headings);
        var starts = columns
            .Select(match => Width(headings.AsSpan(0, match.Index))).ToArray();
        if (starts.Length < 3)
            throw new FormatException("WinGet returned an incomplete table header.");

        var packages = new List<Package>();
        foreach (var line in lines.Skip(separator + 1).Where(line => Width(line) > starts[2]))
        {
            var cells = new string[starts.Length];
            for (var index = 0; index < starts.Length; index++)
                cells[index] = Cell(line, starts[index], index + 1 < starts.Length ? starts[index + 1] : int.MaxValue);

            if (cells[0].Length == 0 || cells[1].Length == 0 || cells[2].Length == 0)
                continue;

            var source = catalog switch
            {
                Catalog.Discover when cells.Length >= 5 || columns[^1].Value == "Source" => cells[^1],
                Catalog.Updates when cells.Length >= 5 => cells[^1],
                Catalog.Installed when cells.Length >= 5 || columns[^1].Value == "Source" => cells[^1],
                _ => ""
            };
            var available = catalog != Catalog.Discover && cells.Length >= 4 && (cells.Length >= 5 || columns[^1].Value != "Source") ? cells[3] : "";
            if (catalog == Catalog.Updates && available.Length == 0)
                continue;
            var package = new Package("WinGet", cells[1], cells[0], cells[2], source, available,
                CanManage: IsFullIdentifier(cells[1]) && (source.Length == 0 || IsFullIdentifier(source)));
            packages.Add(catalog == Catalog.Installed ? ClassifyInstalledPackage(package) : package);
        }
        return packages;
    }

    public const string Unmanaged = "Unmanaged";

    public static Package ClassifyInstalledPackage(Package package) =>
        package.Provider == "WinGet" && package.Source.Length == 0 &&
        (package.Id.StartsWith(@"MSIX\", StringComparison.OrdinalIgnoreCase) ||
         package.Id.StartsWith(@"ARP\", StringComparison.OrdinalIgnoreCase))
            ? package with { Provider = Unmanaged, CanManage = false }
            : package;

    private static bool IsFullIdentifier(string value) =>
        value.Length > 0 && value[0] != '-' && !value.Contains('…') &&
        !value.EndsWith("...", StringComparison.Ordinal) && !value.Any(char.IsControl);

    private static string Cell(string line, int start, int end)
    {
        var offset = 0;
        var left = -1;
        var right = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            if (offset >= end)
                break;
            if (offset >= start && left == -1)
                left = right;
            offset += RuneWidth(rune);
            right += rune.Utf16SequenceLength;
        }
        return left < 0 ? "" : line[left..right].Trim();
    }

    private static int Width(ReadOnlySpan<char> value)
    {
        var width = 0;
        foreach (var rune in value.EnumerateRunes())
            width += RuneWidth(rune);
        return width;
    }

    private static int RuneWidth(System.Text.Rune rune) => rune.Value switch
    {
        >= 0x1100 and <= 0x115F or 0x2329 or 0x232A or
        >= 0x2E80 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or
        >= 0xF900 and <= 0xFAFF or >= 0xFE10 and <= 0xFE19 or
        >= 0xFE30 and <= 0xFE6F or >= 0xFF01 and <= 0xFF60 or
        >= 0xFFE0 and <= 0xFFE6 or >= 0x1F300 and <= 0x1FAFF or
        >= 0x20000 and <= 0x3FFFD => 2,
        _ when System.Text.Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format => 0,
        _ => 1
    };

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex TerminalEscape();

    [GeneratedRegex(@"(?:^|(?<= {2}))\S")]
    private static partial Regex HeaderColumn();

    [GeneratedRegex(@"(?<!\S)(?:Name|Id|Version|Match|Available|Source)(?!\S)")]
    private static partial Regex EnglishHeaderColumn();
}
