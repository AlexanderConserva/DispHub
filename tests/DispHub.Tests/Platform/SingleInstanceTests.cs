// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Platform.Shell;

namespace DispHub.Tests.Platform;

public sealed class SingleInstanceTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [Fact]
    public void TakeOver_AsksTheRunningOneToQuit_ThenBecomesFirst()
    {
        string name = "DispHubTest." + Guid.NewGuid().ToString("N");
        using var running = new ManualResetEventSlim();
        string[]? received = null;

        // The running instance owns its mutex on its own thread and lets go when asked to exit, as DispHub does.
        var owner = new Thread(() =>
        {
            using var first = new SingleInstance(name);
            using var asked = new ManualResetEventSlim();
            first.Activated += (_, args) =>
            {
                received = args;
                asked.Set();
            };
            first.StartListening();
            running.Set();
            asked.Wait(Wait);
        });
        owner.Start();
        Assert.True(running.Wait(Wait, TestContext.Current.CancellationToken));

        using var second = new SingleInstance(name);
        Assert.False(second.IsFirstInstance);

        Assert.True(second.TakeOver(Wait));
        Assert.True(second.IsFirstInstance);
        Assert.Equal<string>(["--exit"], received!);
        owner.Join(Wait);
    }

    [Fact]
    public void TakeOver_WhenAlreadyFirst_DoesNothing()
    {
        using var only = new SingleInstance("DispHubTest." + Guid.NewGuid().ToString("N"));

        Assert.True(only.TakeOver(TimeSpan.Zero));
        Assert.True(only.IsFirstInstance);
    }

    [Fact]
    public void SendToFirstInstance_PreservesNewlinesInsideArguments()
    {
        string name = "DispHubTest." + Guid.NewGuid().ToString("N");
        using var first = new SingleInstance(name);
        using var receivedEvent = new ManualResetEventSlim();
        string[]? received = null;
        first.Activated += (_, args) =>
        {
            received = args;
            receivedEvent.Set();
        };
        first.StartListening();

        using var second = new SingleInstance(name);
        Assert.True(second.SendToFirstInstance(["--a", "line1\nline2", "--b"]));
        Assert.True(receivedEvent.Wait(Wait, TestContext.Current.CancellationToken));
        Assert.Equal<string>(["--a", "line1\nline2", "--b"], received!);
    }

    [Fact]
    public void SendToFirstInstance_SingleArgumentContainingNewline_IsNotSplit()
    {
        string name = "DispHubTest." + Guid.NewGuid().ToString("N");
        using var first = new SingleInstance(name);
        using var receivedEvent = new ManualResetEventSlim();
        string[]? received = null;
        first.Activated += (_, args) =>
        {
            received = args;
            receivedEvent.Set();
        };
        first.StartListening();

        using var second = new SingleInstance(name);
        Assert.True(second.SendToFirstInstance(["disphub://preset?name=line1\nline2"]));
        Assert.True(receivedEvent.Wait(Wait, TestContext.Current.CancellationToken));
        Assert.Equal<string>(["disphub://preset?name=line1\nline2"], received!);
    }

    [Fact]
    public void SplitArguments_UsesNullAndFallsBackToNewlinesForOlderMessages()
    {
        Assert.Empty(SingleInstance.SplitArguments(""));
        Assert.Equal<string>(["disphub://preset?name=a\nb"], SingleInstance.SplitArguments("disphub://preset?name=a\nb\0"));
        Assert.Equal<string>(["--a", "line1\nline2", "--b"], SingleInstance.SplitArguments("--a\0line1\nline2\0--b\0"));
        Assert.Equal<string>(["--first", "--second"], SingleInstance.SplitArguments("--first\n--second"));
    }
}
