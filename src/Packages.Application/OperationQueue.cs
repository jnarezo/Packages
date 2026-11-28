using System.ComponentModel;
using System.Text;
using System.Threading.Channels;
using Packages.Core;
using Packages.Platform.Windows;

namespace Packages.Application;

public sealed class PackageOperation
{
    private readonly object logLock = new();
    private readonly StringBuilder preview = new();
    private StreamWriter? writer;

    internal PackageOperation(PackageAction action, Package package, Command command, IPackageProvider provider)
    {
        Action = action;
        Package = package;
        Command = command;
        Provider = provider;
        LogPath = OperationLogs.NewPath();
    }

    public PackageAction Action { get; }
    public Package Package { get; }
    public Command Command { get; }
    public string LogPath { get; }
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.Now;
    public TaskState State { get; internal set; }
    internal IPackageProvider Provider { get; }

    public string Log
    {
        get { lock (logLock) return preview.ToString(); }
    }

    internal void Append(string line)
    {
        lock (logLock)
        {
            preview.AppendLine(line);
            const int previewLimit = 48_000;
            if (preview.Length > previewLimit)
                preview.Remove(0, preview.Length - previewLimit);
            try
            {
                if (writer is null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                    writer = new StreamWriter(LogPath, append: true) { AutoFlush = true };
                }
                writer.WriteLine(line);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine(error);
            }
        }
    }

    internal void CloseLog()
    {
        lock (logLock)
        {
            try { writer?.Dispose(); }
            catch (IOException error) { System.Diagnostics.Debug.WriteLine(error); }
            writer = null;
        }
    }
}

public sealed class OperationQueue
{
    private readonly Channel<PackageOperation> queue = Channel.CreateUnbounded<PackageOperation>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly List<PackageOperation> active = [];
    private readonly object gate = new();
    private readonly ProcessRunner runner;
    private readonly CatalogService catalog;

    public OperationQueue(ProcessRunner runner, CatalogService catalog)
    {
        this.runner = runner;
        this.catalog = catalog;
        _ = Task.Run(RunAsync);
    }

    public event Action<PackageOperation>? Changed;

    public bool HasWork => ActiveCount > 0;

    public int ActiveCount
    {
        get { lock (gate) return active.Count; }
    }

    public PackageOperation? Enqueue(PackageAction action, Package package)
    {
        var provider = catalog.Providers.Single(provider => provider.Id == package.Provider);
        lock (gate)
        {
            if (active.Any(item => SameTarget(item.Package, package)))
                return null;
            var operation = new PackageOperation(action, package, provider.CreateOperation(action, package), provider);
            active.Add(operation);
            queue.Writer.TryWrite(operation);
            return operation;
        }
    }

    private static bool SameTarget(Package first, Package second) =>
        first.Provider == second.Provider &&
        string.Equals(first.Id, second.Id, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(first.Source, second.Source, StringComparison.OrdinalIgnoreCase) &&
        first.Scope == second.Scope;

    public void Cancel(PackageOperation operation)
    {
        lock (gate)
        {
            if (operation.State != TaskState.Queued)
                return;
            operation.State = TaskState.Cancelled;
            active.Remove(operation);
        }
        Changed?.Invoke(operation);
    }

    private async Task RunAsync()
    {
        await foreach (var operation in queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            lock (gate)
            {
                if (operation.State == TaskState.Cancelled)
                    continue;
                operation.State = TaskState.Running;
            }
            operation.Append(operation.Command.Display);
            Changed?.Invoke(operation);
            var state = TaskState.Failed;
            try
            {
                var result = await runner.RunAsync(operation.Command, operation.Append, CancellationToken.None).ConfigureAwait(false);
                operation.Append($"Exit code {result.ExitCode} (0x{result.ExitCode:X8})");
                state = operation.Provider.IsSuccessfulOperation(result.ExitCode) ? TaskState.Succeeded : TaskState.Failed;
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223)
            {
                operation.Append("The Windows elevation request was cancelled.");
                state = TaskState.Cancelled;
            }
            catch (Exception error)
            {
                operation.Append(error.Message);
            }
            finally
            {
                operation.CloseLog();
                await catalog.InvalidateAsync(operation.Package.Provider).ConfigureAwait(false);
                lock (gate)
                {
                    operation.State = state;
                    active.Remove(operation);
                }
                Changed?.Invoke(operation);
            }
        }
    }
}
