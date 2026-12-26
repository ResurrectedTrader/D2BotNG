using D2BotNG.Services;
using Xunit;

namespace D2BotNG.Tests.Services;

/// <summary>
/// Where a saveItem screenshot is written. It must never replace one already saved, and the
/// item name, which comes from the script, must not leave the images folder or make an
/// invalid file name.
/// </summary>
public sealed class ItemImagePathTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "d2botng-tests", Guid.NewGuid().ToString("N"));

    public ItemImagePathTests() => Directory.CreateDirectory(_directory);

    private void Touch(string name) => File.WriteAllBytes(Path.Combine(_directory, name), []);

    [Fact]
    public void NumbersFromOne()
    {
        Assert.Equal(Path.Combine(_directory, "Shako1.png"), D2BSMessageHandler.NextItemImagePath(_directory, "Shako"));

        Touch("Shako1.png");
        Assert.Equal(Path.Combine(_directory, "Shako2.png"), D2BSMessageHandler.NextItemImagePath(_directory, "Shako"));
    }

    [Fact]
    public void DoesNotReuseANameAfterADeletion()
    {
        // Shako1 was deleted: one file left, but the count's next name is taken.
        Touch("Shako2.png");

        Assert.Equal(Path.Combine(_directory, "Shako3.png"), D2BSMessageHandler.NextItemImagePath(_directory, "Shako"));
    }

    [Fact]
    public void ReplacesCharactersThatAreNotValidInAFileName()
    {
        Assert.Equal(Path.Combine(_directory, ".._a_b_c__1.png"), D2BSMessageHandler.NextItemImagePath(_directory, @"..\a/b:c*?"));
        Assert.Equal(Path.Combine(_directory, "Rune_ Ber1.png"), D2BSMessageHandler.NextItemImagePath(_directory, "Rune\n Ber"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temp directory left behind is harmless.
        }
    }
}
