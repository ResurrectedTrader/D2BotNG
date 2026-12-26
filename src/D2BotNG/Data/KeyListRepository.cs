using System.Text.Json;
using D2BotNG.Core.Protos;
using D2BotNG.Engine.Handoff;

namespace D2BotNG.Data;

public class KeyListRepository : FileRepository<KeyList, KeyListCollection>, IHandoffParticipant
{
    private readonly Dictionary<string, int> _currentIndex = new();

    public KeyListRepository(Paths paths, DataWriteGate writeGate) : base(paths, writeGate, "keylists.json") { }

    protected override string GetKey(KeyList k) => k.Name;

    protected override IList<KeyList> GetItems(KeyListCollection list) => list.KeyLists;

    protected override KeyListCollection CreateList(IEnumerable<KeyList> items)
    {
        var list = new KeyListCollection();
        list.KeyLists.AddRange(items);
        return list;
    }

    public async Task<CDKey?> GetNextAvailableKeyAsync(string keyListName, IReadOnlySet<string> usedKeyNames)
    {
        var keyList = await GetByKeyAsync(keyListName);
        if (keyList == null)
            return null;

        var keys = keyList.Keys;
        if (keys.Count == 0) return null;

        await Lock.WaitAsync();
        try
        {
            _currentIndex.TryGetValue(keyListName, out var startIndex);

            for (int i = 0; i < keys.Count; i++)
            {
                var index = (startIndex + i) % keys.Count;
                var key = keys[index];

                if (!usedKeyNames.Contains(key.Name) && !key.Held)
                {
                    _currentIndex[keyListName] = (index + 1) % keys.Count;
                    return key;
                }
            }

            return null;
        }
        finally
        {
            Lock.Release();
        }
    }

    /// <summary>Increments a key's realm-down count. Returns false when the key is unknown.</summary>
    public Task<bool> RecordRealmDownAsync(string keyListName, string keyName) =>
        MutateAllAsync(lists =>
        {
            var key = lists.FirstOrDefault(l => GetKey(l) == keyListName)?.Keys.FirstOrDefault(k => k.Name == keyName);
            if (key == null) return false;
            key.RealmDowns++;
            return true;
        });

    /// <summary>
    /// Keeps the holds of an edited list. The editor sends keys as text, which has no place for
    /// a hold, so every save would otherwise release them all. Matched by name, as in D2Bot#.
    /// </summary>
    internal static void CarryOverHolds(KeyList existing, KeyList updated)
    {
        var held = existing.Keys.Where(k => k.Held).Select(k => k.Name).ToHashSet();
        foreach (var key in updated.Keys)
        {
            if (held.Contains(key.Name))
                key.Held = true;
        }
    }

    public string HandoffKey => "keyState";

    public async Task<object?> SnapshotAsync()
    {
        Dictionary<string, int> cursors;
        await Lock.WaitAsync();
        try
        {
            cursors = new Dictionary<string, int>(_currentIndex);
        }
        finally
        {
            Lock.Release();
        }

        var held = new List<HeldKeyDto>();
        var all = await GetAllAsync();
        foreach (var list in all)
        {
            foreach (var key in list.Keys)
            {
                if (key.Held) held.Add(new HeldKeyDto { KeyList = list.Name, KeyName = key.Name });
            }
        }

        return new KeyStateDto { RotationCursors = cursors, HeldKeys = held };
    }

    public async Task RestoreAsync(JsonElement payload, JsonSerializerOptions options)
    {
        var dto = payload.Deserialize<KeyStateDto>(options);
        if (dto == null) return;

        await Lock.WaitAsync();
        try
        {
            foreach (var (k, v) in dto.RotationCursors)
                _currentIndex[k] = v;
        }
        finally
        {
            Lock.Release();
        }

        var all = await GetAllAsync();
        foreach (var held in dto.HeldKeys)
        {
            var list = all.FirstOrDefault(k => GetKey(k) == held.KeyList);
            var key = list?.Keys.FirstOrDefault(k => k.Name == held.KeyName);
            key?.Held = true;
        }
    }
}
