using D2BotNG.Engine;
using Xunit;

namespace D2BotNG.Tests.Engine;

/// <summary>
/// The concurrent-start limit across settings saves. Settings are saved for reasons that have
/// nothing to do with it (the main window saves its geometry after every move), and each save
/// used to replace the semaphore, forgetting every start already holding a slot.
/// </summary>
public class StartupPacingTests
{
    [Fact]
    public void AnUnrelatedSaveKeepsTheSlotsAlreadyTaken()
    {
        var semaphore = ProfileEngine.NextStartupSemaphore(null, 0, 2);
        Assert.NotNull(semaphore);
        Assert.True(semaphore.Wait(0));
        Assert.True(semaphore.Wait(0));

        var afterSave = ProfileEngine.NextStartupSemaphore(semaphore, 2, 2);

        Assert.Same(semaphore, afterSave);
        Assert.False(afterSave!.Wait(0));
    }

    [Fact]
    public void ChangingTheLimitTakesEffect()
    {
        var semaphore = ProfileEngine.NextStartupSemaphore(null, 0, 2);

        var raised = ProfileEngine.NextStartupSemaphore(semaphore, 2, 3);
        Assert.NotNull(raised);
        Assert.NotSame(semaphore, raised);
        Assert.Equal(3, raised.CurrentCount);

        Assert.Null(ProfileEngine.NextStartupSemaphore(raised, 3, 0));
    }

    [Fact]
    public void NoLimitStaysNoLimit()
    {
        Assert.Null(ProfileEngine.NextStartupSemaphore(null, 0, 0));
    }
}
