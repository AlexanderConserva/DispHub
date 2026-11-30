// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Extensions.Logging;

namespace DispHub.Services;

/// <summary>Writes one log file per day to the logs folder and keeps the last week. Never throws.</summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private const int DaysToKeep = 7;
    private const int MaxQueued = 10_000;
    private readonly string _directory;
    private readonly ConcurrentQueue<string> _queue = new();
    private int _queuedCount;
    private int _draining;
    private volatile bool _disposed;
    private bool _directoryEnsured;
    private Task _drainTask = Task.CompletedTask;

    public FileLoggerProvider(string directory)
    {
        _directory = directory;
        DeleteOldFiles();
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
        _disposed = true;
        try
        {
            _drainTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }
    }

    private void Enqueue(string line)
    {
        if (_disposed)
            return;
        if (Interlocked.Increment(ref _queuedCount) > MaxQueued)
        {
            Interlocked.Decrement(ref _queuedCount);
            return;
        }
        _queue.Enqueue(line);
        ScheduleDrain();
    }

    private void ScheduleDrain()
    {
        if (Interlocked.CompareExchange(ref _draining, 1, 0) == 0)
            _drainTask = Task.Run(Drain);
    }

    private void Drain()
    {
        var batch = new StringBuilder();
        while (true)
        {
            try
            {
                while (_queue.TryDequeue(out string? line))
                {
                    Interlocked.Decrement(ref _queuedCount);
                    batch.Append(line);
                }

                if (batch.Length > 0)
                {
                    try
                    {
                        if (!_directoryEnsured)
                        {
                            Directory.CreateDirectory(_directory);
                            _directoryEnsured = true;
                        }
                        string path = Path.Combine(_directory, $"disphub-{DateTime.Now:yyyy-MM-dd}.log");
                        File.AppendAllText(path, batch.ToString(), Encoding.UTF8);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _directoryEnsured = false;
                        // Logging must never take the app down.
                    }
                    batch.Clear();
                }
            }
            finally
            {
                Interlocked.Exchange(ref _draining, 0);
            }

            if (_queue.IsEmpty || Interlocked.CompareExchange(ref _draining, 1, 0) != 0)
                return;
        }
    }

    private void DeleteOldFiles()
    {
        try
        {
            if (!Directory.Exists(_directory))
                return;
            foreach (string file in Directory.GetFiles(_directory, "disphub-*.log").Order().SkipLast(DaysToKeep))
                File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        private readonly string _category = category[(category.LastIndexOf('.') + 1)..];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;
            var line = new StringBuilder()
                .Append(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture))
                .Append(' ').Append(logLevel.ToString()[..4].ToUpperInvariant())
                .Append(' ').Append(_category).Append(": ").Append(formatter(state, exception));
            if (exception is not null)
                line.AppendLine().Append(exception);
            provider.Enqueue(line.AppendLine().ToString());
        }
    }
}
