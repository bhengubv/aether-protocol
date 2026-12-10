// SPDX-License-Identifier: MIT
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AetherNetNodeService.Host.Devices;

/// <summary>A signed <c>DeviceLink</c>, and which of the person's devices signed it.</summary>
/// <param name="By">The tag of the device that vouched.</param>
/// <param name="Link">The serialized link: the device vouched for, its key, when, and the signature.</param>
public sealed record Vouch(string By, byte[] Link);

/// <summary>Another of this person's devices.</summary>
/// <param name="Tag">Its AetherTag.</param>
/// <param name="PublicKey">Its public key, which the tag derives from.</param>
/// <param name="Name">What it is called where the person lists their devices.</param>
/// <param name="AddedAtMs">When this device learned of it.</param>
/// <param name="Links">The person's devices vouching for it, each signed.</param>
/// <param name="PairedAtMs">
/// When the person last paired it with this device directly, confirming here; 0 when it was learned from another device.
/// A cut-off older than this is not taken: the person took it back since.
/// </param>
public sealed record OwnDevice(string Tag, byte[] PublicKey, string Name, long AddedAtMs, IReadOnlyList<Vouch> Links, long PairedAtMs = 0);

/// <summary>
/// The person's other devices, as this device knows them — kept on this device only, sealed behind AetherNet's lock.
/// </summary>
/// <remarks>
/// <para>
/// IDENTITY_AND_DATA_SOVEREIGNTY.md §3: the link between a person's devices lives only on those devices, sealed, and no
/// server ever sees it. So this is a sealed file beside the identity, opened by the same data key, and nowhere else.
/// Where AetherNetService runs without a data key (a test, a host with no lock), it is a plain file in the service's
/// own folder.
/// </para>
/// <para>
/// Also kept: the links by which the person's other devices vouch for this one, so it can show them.
/// </para>
/// </remarks>
public sealed class OwnDevices
{
    /// <summary>The sealed file's name.</summary>
    public const string FileName = "aether-node-devices.sealed";

    /// <summary>The file's name where there is no data key to seal it with.</summary>
    public const string PlainFileName = "aether-node-devices.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Null: held in memory only, never written (InMemory).
    private readonly string? _path;
    private readonly SealedFiles? _sealed;
    private readonly object _gate = new();
    private List<OwnDevice> _devices = [];
    private List<Vouch> _mine = [];
    private HashSet<string> _revoked = new(StringComparer.OrdinalIgnoreCase);

    // The key of each device cut off, where it was known, and when it was cut off: what this device needs to sign that
    // one off again — with its first time, so an old cut-off never passes for a new one — for a device of the person's
    // that was away when it happened (DevicePairing's catch-up).
    private Dictionary<string, (byte[] Key, long AtMs)> _revokedKeys = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="directory">The service's own data folder.</param>
    /// <param name="files">The data key's files; null where there is none.</param>
    public OwnDevices(string directory, SealedFiles? files = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        _sealed = files;
        _path = Path.Combine(directory, files is null ? PlainFileName : FileName);
        Load();
    }

    private OwnDevices()
    {
    }

    /// <summary>
    /// A list held in memory only, never read from or written to a file: for what must not wait on a disk. A pairing
    /// test on the dev PC failed when its disk stalled for half a minute: the device showing its code writes this list
    /// several times before it answers, and the answer missed the test's twenty seconds (2026-12-10).
    /// </summary>
    public static OwnDevices InMemory() => new();

    /// <summary>Raised when a device is added, changed or removed.</summary>
    public event Action? Changed;

    /// <summary>The person's other devices.</summary>
    public IReadOnlyList<OwnDevice> All
    {
        get { lock (_gate) return _devices.ToArray(); }
    }

    /// <summary>The person's other devices vouching for this one.</summary>
    public IReadOnlyList<Vouch> VouchingForMe
    {
        get { lock (_gate) return _mine.ToArray(); }
    }

    /// <summary>Whether that tag is one of the person's other devices.</summary>
    public bool Contains(string tag)
    {
        lock (_gate) return _devices.Any(d => Same(d.Tag, tag));
    }

    /// <summary>The device with that tag, or null.</summary>
    public OwnDevice? Find(string tag)
    {
        lock (_gate) return _devices.FirstOrDefault(d => Same(d.Tag, tag));
    }

    /// <summary>Whether that device was cut off: it is not learned again from another device's list.</summary>
    public bool IsRevoked(string tag)
    {
        lock (_gate) return _revoked.Contains(tag);
    }

    /// <summary>
    /// The devices cut off whose keys are known, and when each was first cut off, so that this device can tell another of
    /// the person's of them.
    /// </summary>
    public IReadOnlyList<(string Tag, byte[] Key, long RevokedAtMs)> RevokedWithKeys
    {
        get { lock (_gate) return _revokedKeys.Select(r => (r.Key, r.Value.Key, r.Value.AtMs)).ToArray(); }
    }

    /// <summary>
    /// Cut a device off: forget it, and do not learn it again from another device's list. Pairing with it directly, with
    /// the person confirming, is what takes it back (<see cref="Unrevoke"/>).
    /// </summary>
    /// <param name="tag">The device cut off.</param>
    /// <param name="key">Its key, where known: kept, so that a device of the person's that was away hears of it later.</param>
    /// <param name="revokedAtMs">When it was cut off; the first time is the one kept.</param>
    public void Revoke(string tag, byte[]? key = null, long revokedAtMs = 0)
    {
        lock (_gate)
        {
            _devices.RemoveAll(d => Same(d.Tag, tag));
            _mine.RemoveAll(v => Same(v.By, tag));
            _revoked.Add(tag);
            if (key is { Length: > 0 })
            {
                var at = _revokedKeys.TryGetValue(tag, out var known) && known.AtMs > 0 && (revokedAtMs <= 0 || known.AtMs < revokedAtMs)
                    ? known.AtMs
                    : revokedAtMs;
                _revokedKeys[tag] = (key, at);
            }

            Save();
        }

        Changed?.Invoke();
    }

    /// <summary>The person paired a device that was cut off, so it is theirs again.</summary>
    public void Unrevoke(string tag)
    {
        lock (_gate)
        {
            var keyed = _revokedKeys.Remove(tag);
            if (!_revoked.Remove(tag) && !keyed) return;
            Save();
        }
    }

    /// <summary>This device was cut off by the person's others: it forgets every one of them.</summary>
    public void ForgetAll()
    {
        lock (_gate)
        {
            if (_devices.Count == 0 && _mine.Count == 0) return;
            _devices.Clear();
            _mine.Clear();
            Save();
        }

        Changed?.Invoke();
    }

    /// <summary>Add a device, or add to what is known of it: its links join the ones already held.</summary>
    /// <remarks>A device that was cut off is not added: <see cref="Unrevoke"/> first, when the person pairs it.</remarks>
    public void Put(OwnDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        lock (_gate)
        {
            if (_revoked.Contains(device.Tag)) return;
            var index = _devices.FindIndex(d => Same(d.Tag, device.Tag));
            if (index < 0)
            {
                _devices.Add(device);
            }
            else
            {
                var known = _devices[index];
                var links = known.Links.ToList();
                foreach (var link in device.Links)
                    if (!links.Any(l => Same(l.By, link.By) && l.Link.AsSpan().SequenceEqual(link.Link))) links.Add(link);
                _devices[index] = known with
                {
                    Name = string.IsNullOrWhiteSpace(device.Name) ? known.Name : device.Name,
                    Links = links,
                    PairedAtMs = Math.Max(known.PairedAtMs, device.PairedAtMs),
                };
            }

            Save();
        }

        Changed?.Invoke();
    }

    /// <summary>Keep a link by which another of the person's devices vouches for this one.</summary>
    public void VouchedForMe(Vouch vouch)
    {
        ArgumentNullException.ThrowIfNull(vouch);
        lock (_gate)
        {
            if (_mine.Any(v => Same(v.By, vouch.By) && v.Link.AsSpan().SequenceEqual(vouch.Link))) return;
            _mine.Add(vouch);
            Save();
        }

        Changed?.Invoke();
    }

    /// <summary>Forget a device. False when it was not one.</summary>
    public bool Remove(string tag)
    {
        lock (_gate)
        {
            if (_devices.RemoveAll(d => Same(d.Tag, tag)) == 0) return false;
            _mine.RemoveAll(v => Same(v.By, tag));
            Save();
        }

        Changed?.Invoke();
        return true;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void Load()
    {
        if (_path is null) return;
        var text = _sealed is null ? (File.Exists(_path) ? File.ReadAllText(_path) : null) : _sealed.ReadText(_path);
        if (string.IsNullOrWhiteSpace(text)) return;

        var file = JsonSerializer.Deserialize<StoredFile>(text, Json);
        _devices = file?.Devices?.Select(d => d.ToDevice()).ToList() ?? [];
        _mine = file?.VouchingForMe?.Select(v => v.ToVouch()).ToList() ?? [];
        _revoked = new HashSet<string>(file?.Revoked ?? [], StringComparer.OrdinalIgnoreCase);
        _revokedKeys = new Dictionary<string, (byte[] Key, long AtMs)>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in file?.RevokedKeys ?? [])
        {
            if (string.IsNullOrEmpty(r.Tag) || string.IsNullOrEmpty(r.Key) || !_revoked.Contains(r.Tag)) continue;
            try { _revokedKeys[r.Tag] = (Convert.FromBase64String(r.Key), r.AtMs); }
            catch (FormatException) { }
        }
    }

    private void Save()
    {
        if (_path is null) return;
        var text = JsonSerializer.Serialize(new StoredFile
        {
            Version = 1,
            Devices = _devices.Select(StoredDevice.From).ToList(),
            VouchingForMe = _mine.Select(StoredVouch.From).ToList(),
            Revoked = _revoked.Count == 0 ? null : _revoked.ToList(),
            RevokedKeys = _revokedKeys.Count == 0
                ? null
                : _revokedKeys.Select(r => new StoredRevokedKey { Tag = r.Key, Key = Convert.ToBase64String(r.Value.Key), AtMs = r.Value.AtMs }).ToList(),
        }, Json);

        if (_sealed is not null)
        {
            _sealed.WriteText(_path, text);
            return;
        }

        if (Path.GetDirectoryName(_path) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, _path, overwrite: true);
    }

    private sealed class StoredFile
    {
        public int Version { get; set; }
        public List<StoredDevice>? Devices { get; set; }
        public List<StoredVouch>? VouchingForMe { get; set; }
        public List<string>? Revoked { get; set; }

        /// <summary>The keys of the devices cut off, where known. Absent from files written before it was kept.</summary>
        public List<StoredRevokedKey>? RevokedKeys { get; set; }
    }

    private sealed class StoredRevokedKey
    {
        public string Tag { get; set; } = "";
        public string Key { get; set; } = "";
        public long AtMs { get; set; }
    }

    private sealed class StoredDevice
    {
        public string Tag { get; set; } = "";
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public long AddedAtMs { get; set; }
        public List<StoredVouch>? Links { get; set; }

        /// <summary>When the person last paired it here directly; absent (0) from files written before it was kept.</summary>
        public long PairedAtMs { get; set; }

        public static StoredDevice From(OwnDevice d) => new()
        {
            Tag = d.Tag,
            Key = Convert.ToBase64String(d.PublicKey),
            Name = d.Name,
            AddedAtMs = d.AddedAtMs,
            Links = d.Links.Select(StoredVouch.From).ToList(),
            PairedAtMs = d.PairedAtMs,
        };

        public OwnDevice ToDevice() => new(Tag, Convert.FromBase64String(Key), Name, AddedAtMs,
            Links?.Select(l => l.ToVouch()).ToList() ?? [], PairedAtMs);
    }

    private sealed class StoredVouch
    {
        public string By { get; set; } = "";
        public string Link { get; set; } = "";

        public static StoredVouch From(Vouch v) => new() { By = v.By, Link = Convert.ToBase64String(v.Link) };

        public Vouch ToVouch() => new(By, Convert.FromBase64String(Link));
    }
}
