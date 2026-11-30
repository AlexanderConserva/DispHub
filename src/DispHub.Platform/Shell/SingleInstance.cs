// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace DispHub.Platform.Shell;

/// <summary>
/// Keeps one DispHub per user session. A second launch sends its command line (e.g. a disphub:// link) to the
/// first one and exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const int MaxPayloadBytes = 16 * 1024;
    private const int MaxArguments = 64;
    private const int PipeMapCapacity = 256;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(2);
    private static ReadOnlySpan<byte> FrameMagic => "DHI\x01"u8;

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cancel = new();
    private MemoryMappedFile? _pipeNameMap;
    private string _pipeName;
    private bool _owned;

    public SingleInstance(string name = "DispHub")
    {
        _mutex = new Mutex(initiallyOwned: true, $@"Local\{name}.SingleInstance", out _owned);
        Name = name;
        _pipeName = LegacyPipeNameFor(name);
    }

    public string Name { get; }

    public bool IsFirstInstance => _owned;

    /// <summary>Raised on a background thread with the arguments another launch forwarded.</summary>
    public event EventHandler<string[]>? Activated;

    public void StartListening()
    {
        PublishRandomPipeName();
        _ = Task.Run(ListenAsync);
    }

    /// <summary>Sends <paramref name="args"/> to the running instance. Returns false if it couldn't be reached.</summary>
    public bool SendToFirstInstance(string[] args)
    {
        string pipeName = ReadPublishedPipeName(Name) ?? LegacyPipeNameFor(Name);
        if (TrySend(pipeName, args))
            return true;
        string legacy = LegacyPipeNameFor(Name);
        return !string.Equals(pipeName, legacy, StringComparison.Ordinal) && TrySend(legacy, args);
    }

    private static bool TrySend(string pipeName, string[] args)
    {
        try
        {
            byte[] payload = EncodeArgs(args);
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(TimeSpan.FromSeconds(3));
            client.Write(payload);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Asks the running instance to quit (it restores the colours first) and becomes the first instance once it has.
    /// Returns false if it didn't quit within <paramref name="timeout"/>.
    /// </summary>
    public bool TakeOver(TimeSpan timeout)
    {
        if (_owned)
            return true;
        SendToFirstInstance(["--exit"]);
        try
        {
            _owned = _mutex.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            // It ended without letting go: the mutex is ours anyway.
            _owned = true;
        }
        return _owned;
    }

    public void Dispose()
    {
        _cancel.Cancel();
        _pipeNameMap?.Dispose();
        _pipeNameMap = null;
        if (_owned)
            _mutex.ReleaseMutex();
        _mutex.Dispose();
        _cancel.Dispose();
    }

    private async Task ListenAsync()
    {
        while (!_cancel.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cancel.Token);
                using var readCancel = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token);
                readCancel.CancelAfter(ReadTimeout);
                byte[]? payload = await ReadPayloadAsync(server, readCancel.Token);
                if (payload is not null && TryDecodeArgs(payload, out string[] args))
                    Activated?.Invoke(this, args);
            }
            catch (OperationCanceledException) when (_cancel.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                // One peer stalled mid-write: drop the connection and keep listening.
            }
            catch (UnauthorizedAccessException)
            {
                // Another user may already hold this pipe name: pick a fresh unguessable name and retry.
                PublishRandomPipeName();
                if (!await DelayBackoffAsync())
                    return;
            }
            catch (IOException)
            {
                // A client disconnected mid-write, or the pipe is busy: wait a moment, then keep listening.
                if (!await DelayBackoffAsync())
                    return;
            }
        }
    }

    private async Task<bool> DelayBackoffAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), _cancel.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task<byte[]?> ReadPayloadAsync(Stream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[1024];
        while (true)
        {
            int read = await stream.ReadAsync(chunk, ct);
            if (read == 0)
                return buffer.ToArray();
            if (buffer.Length + read > MaxPayloadBytes)
                return null;
            buffer.Write(chunk, 0, read);
        }
    }

    internal static byte[] EncodeArgs(string[] args)
    {
        int totalBytes = FrameMagic.Length + sizeof(int);
        var encoded = new List<byte[]>(Math.Min(args.Length, MaxArguments));
        for (int i = 0; i < args.Length && encoded.Count < MaxArguments; i++)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(args[i] ?? "");
            if (totalBytes + sizeof(int) + utf8.Length > MaxPayloadBytes)
                break;
            encoded.Add(utf8);
            totalBytes += sizeof(int) + utf8.Length;
        }

        using var buffer = new MemoryStream(totalBytes);
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        writer.Write(FrameMagic);
        writer.Write(encoded.Count);
        foreach (byte[] utf8 in encoded)
        {
            writer.Write(utf8.Length);
            writer.Write(utf8);
        }
        writer.Flush();
        return buffer.ToArray();
    }

    internal static bool TryDecodeArgs(byte[] payload, out string[] args)
    {
        if (payload.Length == 0)
        {
            args = [];
            return true;
        }
        if (payload.Length >= FrameMagic.Length && payload.AsSpan(0, FrameMagic.Length).SequenceEqual(FrameMagic))
        {
            using var buffer = new MemoryStream(payload, FrameMagic.Length, payload.Length - FrameMagic.Length, writable: false);
            using var reader = new BinaryReader(buffer, Encoding.UTF8, leaveOpen: true);
            if (buffer.Length < sizeof(int))
            {
                args = [];
                return false;
            }
            int count = reader.ReadInt32();
            if (count < 0 || count > MaxArguments)
            {
                args = [];
                return false;
            }
            var parsed = new List<string>(count);
            for (int i = 0; i < count; i++)
            {
                if (buffer.Length - buffer.Position < sizeof(int))
                {
                    args = [];
                    return false;
                }
                int len = reader.ReadInt32();
                if (len < 0 || len > buffer.Length - buffer.Position)
                {
                    args = [];
                    return false;
                }
                byte[] bytes = reader.ReadBytes(len);
                parsed.Add(Encoding.UTF8.GetString(bytes));
            }
            args = [.. parsed];
            return true;
        }

        // Compatibility with an earlier version forwarding newline-separated arguments during an in-place upgrade.
        string text = Encoding.UTF8.GetString(payload);
        args = text.Split('\n');
        return true;
    }

    private void PublishRandomPipeName()
    {
        string randomPipe = $"{Name}.{Convert.ToHexString(RandomNumberGenerator.GetBytes(16))}";
        try
        {
            _pipeNameMap ??= MemoryMappedFile.CreateOrOpen(MapNameFor(Name), PipeMapCapacity);
            using MemoryMappedViewAccessor view = _pipeNameMap.CreateViewAccessor(0, PipeMapCapacity, MemoryMappedFileAccess.Write);
            byte[] utf8 = Encoding.UTF8.GetBytes(randomPipe);
            if (utf8.Length + sizeof(int) <= PipeMapCapacity)
            {
                view.Write(0, utf8.Length);
                view.WriteArray(sizeof(int), utf8, 0, utf8.Length);
                _pipeName = randomPipe;
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
        }
        _pipeName = LegacyPipeNameFor(Name);
    }

    private static string? ReadPublishedPipeName(string name)
    {
        try
        {
            using MemoryMappedFile map = MemoryMappedFile.OpenExisting(MapNameFor(name), MemoryMappedFileRights.Read);
            using MemoryMappedViewAccessor view = map.CreateViewAccessor(0, PipeMapCapacity, MemoryMappedFileAccess.Read);
            int length = view.ReadInt32(0);
            if (length <= 0 || length > PipeMapCapacity - sizeof(int))
                return null;
            byte[] utf8 = new byte[length];
            view.ReadArray(sizeof(int), utf8, 0, length);
            string pipe = Encoding.UTF8.GetString(utf8);
            return pipe.StartsWith(name + ".", StringComparison.Ordinal) ? pipe : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    private static string MapNameFor(string name) => $@"Local\{name}.SingleInstance.Pipe";

    // Per session, like the mutex: the same user signed in twice (fast user switching, remote desktop) runs two.
    private static string LegacyPipeNameFor(string name)
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return $"{name}.{Environment.UserName}.{process.SessionId}.Activation";
    }
}
