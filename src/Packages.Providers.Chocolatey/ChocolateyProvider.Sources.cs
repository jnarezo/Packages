using Packages.Core;
using Packages.Platform.Windows;

namespace Packages.Providers.Chocolatey;

public sealed partial class ChocolateyProvider
{
    public IReadOnlyList<SourceAction> SourceActions { get; } =
        [SourceAction.Add, SourceAction.Remove, SourceAction.Enable, SourceAction.Disable];

    public async Task<IReadOnlyList<PackageSource>> GetSourcesAsync(CancellationToken cancellationToken)
    {
        var result = await runner.QueryAsync(new(Executable ?? throw new InvalidOperationException("Chocolatey is unavailable."),
            ["source", "list", "--limit-output"]), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode == 2)
            return [];
        SourceValidation.CheckResult(result, Id);
        return ParseSources(result.Output);
    }

    public static IReadOnlyList<PackageSource> ParseSources(string output) =>
        output.Split('\n').Select(line => line.Trim().Split('|'))
            .Where(fields => fields.Length >= 3 && bool.TryParse(fields[2], out _))
            .Select(fields => new PackageSource(fields[0], fields[1], Enabled: !bool.Parse(fields[2])))
            .ToArray();

    public async Task ChangeSourceAsync(SourceAction action, PackageSource source, CancellationToken cancellationToken)
    {
        if (!SourceActions.Contains(action))
            throw new ArgumentOutOfRangeException(nameof(action));
        SourceValidation.Validate(source, action == SourceAction.Add);
        var log = OperationLogs.NewPath();
        var args = new List<string> { "source", action.ToString().ToLowerInvariant(), $"--name={source.Name}", $"--log-file={log}" };
        if (action == SourceAction.Add)
            args.Add($"--source={source.Location}");
        var result = await runner.RunAsync(new(Executable ?? throw new InvalidOperationException("Chocolatey is unavailable."),
            args, log), null, cancellationToken).ConfigureAwait(false);
        SourceValidation.CheckResult(result, Id);
    }
}
