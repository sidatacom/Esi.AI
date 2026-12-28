using Esi.AI.Studio.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Esi.AI.Studio.Tests;

[TestClass]
public sealed class AudioTurnCancellationTests
{
    [TestMethod]
    public void TryCancel_WithActiveTurn_CancelsTurnExactlyOnce()
    {
        var gate = new AudioTurnCancellation();
        var turnId = Guid.NewGuid();
        using var cancellation = gate.BeginTurn(turnId, CancellationToken.None);

        var first = gate.TryCancel(out var firstTurnId);
        var second = gate.TryCancel(out var secondTurnId);

        Assert.IsTrue(first);
        Assert.AreEqual(turnId, firstTurnId);
        Assert.IsFalse(second);
        Assert.AreEqual(turnId, secondTurnId);
        Assert.IsTrue(cancellation.IsCancellationRequested);
        Assert.IsTrue(gate.IsBusy);
    }

    [TestMethod]
    public void BeginTurn_WhenPreviousTurnCompleted_AllowsNewTurn()
    {
        var gate = new AudioTurnCancellation();
        var firstTurnId = Guid.NewGuid();
        using var first = gate.BeginTurn(firstTurnId, CancellationToken.None);

        gate.Complete(firstTurnId);
        var secondTurnId = Guid.NewGuid();
        using var second = gate.BeginTurn(secondTurnId, CancellationToken.None);

        Assert.IsTrue(gate.IsBusy);
        Assert.IsFalse(second.IsCancellationRequested);
    }

    [TestMethod]
    public void BeginTurn_WithActiveTurn_ThrowsInvalidOperationException()
    {
        var gate = new AudioTurnCancellation();
        using var first = gate.BeginTurn(Guid.NewGuid(), CancellationToken.None);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => gate.BeginTurn(Guid.NewGuid(), CancellationToken.None));
    }
}
