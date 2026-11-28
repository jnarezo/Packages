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
    public bool CancellationRequested { get; internal set; }
    public bool CanCancel => (State is TaskState.Queued or TaskState.Running) && !CancellationRequested;
    internal IPackageProvider Provider { get; }
    internal CancellationTokenSource? Cancellation { get; set; }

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

    public PackageOperation? FindActive(Package package)
    {
        lock (gate)
            return active.FirstOrDefault(item => SameTarget(item.Package, package));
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
        (first.Source.Length == 0 || second.Source.Length == 0 ||
            first.Source.Equals(second.Source, StringComparison.OrdinalIgnoreCase)) &&
        (first.Scope.Length == 0 || second.Scope.Length == 0 ||
            first.Scope.Equals(second.Scope, StringComparison.OrdinalIgnoreCase));

    public void Cancel(PackageOperation operation)
    {
        lock (gate)
        {
            if (!operation.CanCancel)
                return;
            operation.CancellationRequested = true;
            if (operation.State == TaskState.Queued)
            {
                operation.State = TaskState.Cancelled;
                active.Remove(operation);
            }
            else
                operation.Cancellation!.Cancel();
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
                operation.Cancellation = new();
                operation.State = TaskState.Running;
            }
            operation.Append(operation.Command.Display);
            Changed?.Invoke(operation);
            var state = TaskState.Failed;
            try
            {
                var result = await runner.RunAsync(operation.Command, operation.Append, operation.Cancellation.Token).ConfigureAwait(false);
                operation.Append($"Exit code {result.ExitCode} (0x{result.ExitCode:X8})");
                state = operation.Provider.IsSuccessfulOperation(result.ExitCode) ? TaskState.Succeeded : TaskState.Failed;
            }
            catch (OperationCanceledException) when (operation.CancellationRequested)
            {
                operation.Append("Cancellation requested. The package command was stopped.");
                state = TaskState.Cancelled;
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
                    operation.Cancellation.Dispose();
                    operation.Cancellation = null;
                    operation.State = state;
                    active.Remove(operation);
                }
                _ = catalog.ReconcileInstalledAsync(operation.Provider, operation.Action,
                    operation.Package, state == TaskState.Succeeded);
                Changed?.Invoke(operation);
            }
        }
    }
}
