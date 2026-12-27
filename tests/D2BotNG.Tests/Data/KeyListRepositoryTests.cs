using D2BotNG.Core.Protos;
using D2BotNG.Data;
using Xunit;

namespace D2BotNG.Tests.Data;

/// <summary>A hold made on the Keys page has to survive an edit of its key list.</summary>
public class KeyListRepositoryTests
{
    private static CDKey Key(string name, string classic) => new() { Name = name, Classic = classic, Expansion = classic + "-x" };

    [Fact]
    public void AnEditKeepsHoldsMatchedByName()
    {
        var existing = new KeyList { Name = "list", Keys = { Key("k1", "AAA"), Key("k2", "BBB") } };
        existing.Keys[0].Held = true;

        // What the editor sends: keys parsed from text, none held.
        var updated = new KeyList { Name = "list", Keys = { Key("k3", "CCC"), Key("k2", "BBB"), Key("k1", "AAA") } };

        KeyListRepository.CarryOverHolds(existing, updated);

        Assert.Equal([false, false, true], updated.Keys.Select(k => k.Held));
    }
}
