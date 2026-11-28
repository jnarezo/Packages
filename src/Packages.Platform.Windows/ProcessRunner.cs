using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Packages.Core;

namespace Packages.Platform.Windows;

public sealed class ProcessRunner
{
    public static string? FindOnPath(string file)
    {
        var paths = new[]
        {
            Environment.GetEnvironmentVariable("PATH"),
            OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) : null,
            OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) : null
        };
        foreach (var directory in string.Join(Path.PathSeparator, paths).Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory))
                continue;
            var candidate = Path.Combine(Environment.ExpandEnvironmentVariables(directory.Trim('"')), file);
            if (Path.IsPathFullyQualified(candidate) && File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    public async Task<CommandResult> QueryAsync(Command command, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            return await RunAsync(command, null, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"{Path.GetFileName(command.File)} took too long to respond.");
        }
    }

    public async Task<CommandResult> RunAsync(Command command, Action<string>? log, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(command.File)
        {
            WorkingDirectory = Environment.SystemDirectory
        };

        foreach (var argument in command.Arguments)
            start.ArgumentList.Add(argument);

        if (command.RunElevated || command.ElevationLog is not null)
        {
            var logPath = command.ElevationLog;
            if (logPath is not null)
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            start.UseShellExecute = true;
            start.Verb = "runas";
            start.WindowStyle = ProcessWindowStyle.Minimized;
            using var elevated = Process.Start(start) ?? throw new InvalidOperationException("The elevated command could not start.");
            try
            {
                await elevated.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (await TryStopAsync(elevated, log).ConfigureAwait(false))
                    throw;
            }
            var details = logPath is null ? "" : File.Exists(logPath)
                ? await File.ReadAllTextAsync(logPath).ConfigureAwait(false)
                : "The elevated command did not write an operation log.";
            log?.Invoke(details);
            return new(elevated.ExitCode, details, "");
        }

        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.RedirectStandardInput = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;

        using var process = Process.Start(start) ?? throw new InvalidOperationException("The command could not start.");
        process.StandardInput.Close();
        try
        {
            var output = ReadAsync(process.StandardOutput, log, cancellationToken);
            var errors = ReadAsync(process.StandardError, log, cancellationToken);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
            return new(process.ExitCode, await output.ConfigureAwait(false), await errors.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (await TryStopAsync(process, log).ConfigureAwait(false))
                throw;
            return new(process.ExitCode, "", "");
        }
    }

    private static async Task<bool> TryStopAsync(Process process, Action<string>? log)
    {
        bool stopped = false;
        try
        {
            process.Kill(entireProcessTree: true);
            stopped = true;
        }
        catch (InvalidOperationException) when (process.HasExited) { }
        catch (Win32Exception)
        {
            log?.Invoke("Windows did not allow the process to be stopped. Waiting for it to finish.");
        }
        await process.WaitForExitAsync().ConfigureAwait(false);
        return stopped;
    }

    private static async Task<string> ReadAsync(StreamReader reader, Action<string>? log, CancellationToken cancellationToken)
    {
        var output = new StringBuilder();
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (log is null)
                output.AppendLine(line);
            else if (line.Length != 0)
                log(line);
        }
        return output.ToString();
    }
}
