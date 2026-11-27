using System.Text.Json;
using Packages.Core;

namespace Packages.Providers.WinGet;

public sealed partial class WinGetProvider
{
    public IReadOnlyList<SourceAction> SourceActions { get; } = [SourceAction.Add, SourceAction.Remove, SourceAction.Update];

    public async Task<IReadOnlyList<PackageSource>> GetSourcesAsync(CancellationToken cancellationToken)
    {
        var result = await runner.QueryAsync(new(Executable ?? throw new InvalidOperationException("WinGet is unavailable."),
            ["source", "export", "--disable-interactivity"]), cancellationToken).ConfigureAwait(false);
        SourceValidation.CheckResult(result, Id);
        return ParseSources(result.Output);
    }

    public static IReadOnlyList<PackageSource> ParseSources(string output)
    {
        output = output.Trim();
        // WinGet reports an empty source list as a localized message.
        if (!output.StartsWith('{') && !output.StartsWith('['))
            return [];
        try
        {
            using var json = JsonDocument.Parse(output);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Sources", out var sources))
                root = sources;
            return root.ValueKind == JsonValueKind.Array
                ? root.EnumerateArray().Select(ReadSource).ToArray() : [ReadSource(root)];
        }
        catch (JsonException) when (output.Contains('\n'))
        {
            return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line =>
                {
                    using var json = JsonDocument.Parse(line);
                    return ReadSource(json.RootElement);
                }).ToArray();
        }
    }

    private static PackageSource ReadSource(JsonElement row) =>
        new(row.GetProperty("Name").GetString()!, row.GetProperty("Arg").GetString()!,
            row.TryGetProperty("Type", out var type) ? type.GetString() ?? "" : "");

    public async Task ChangeSourceAsync(SourceAction action, PackageSource source, CancellationToken cancellationToken)
    {
        if (!SourceActions.Contains(action))
            throw new ArgumentOutOfRangeException(nameof(action));
        SourceValidation.Validate(source, action == SourceAction.Add);
        var args = new List<string> { "source", action.ToString().ToLowerInvariant(), "--name", source.Name, "--disable-interactivity" };
        if (action == SourceAction.Add)
        {
            args.AddRange(["--arg", source.Location, "--accept-source-agreements"]);
            if (source.Detail == "Microsoft.Rest")
                args.AddRange(["--type", source.Detail]);
        }
        var command = new Command(Executable ?? throw new InvalidOperationException("WinGet is unavailable."), args,
            RunElevated: action is SourceAction.Add or SourceAction.Remove);
        var result = command.RunElevated
            ? await runner.RunAsync(command, null, cancellationToken).ConfigureAwait(false)
            : await runner.QueryAsync(command, cancellationToken).ConfigureAwait(false);
        SourceValidation.CheckResult(result, Id);
    }
}
