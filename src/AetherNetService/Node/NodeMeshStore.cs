// SPDX-License-Identifier: MIT
using System.Text.Json;
using AetherNet.Mesh;
using AetherNetNodeService.Host;

namespace AetherNetService;

/// <summary>
/// The node's own persistence for the two mesh directory seams: the peer routing keys it has learned inside
/// established sessions (<see cref="IPeerRoutingKeyStore"/>), and the gateway flags plus contact roster the
/// proxy directory reads (<see cref="IProxyDirectoryStore"/>). The Aether app kept these rows in its SQLite
/// database; the node keeps them as small JSON files in its own private directory, so the mesh owns no
/// storage of its own and a restart does not make the node forget who it can recognise behind a rotating
/// address.
/// </summary>
internal sealed class NodeMeshStore : IPeerRoutingKeyStore, IProxyDirectoryStore
{
    private readonly object _gate = new();
    private readonly string _keysPath;
    private readonly string _flagsPath;
    private readonly Dictionary<string, byte[]> _routingKeys;
    private readonly Dictionary<string, bool> _flags;

    private readonly SealedFiles? _sealed;

    /// <param name="directory">AetherNetService's own directory.</param>
    /// <param name="files">
    /// The files sealed with AetherNetService's data key. The routing keys recognise each contact behind a rotating
    /// address, so read off the device they would let anybody follow those contacts: they are kept sealed. Files kept in
    /// the clear before the lock are moved in on the first start. Null keeps them in the clear (tests).
    /// </param>
    public NodeMeshStore(string directory, SealedFiles? files = null)
    {
        _sealed = files;
        var plainKeys = Path.Combine(directory, "aether-node-routing-keys.json");
        var plainFlags = Path.Combine(directory, "aether-node-flags.json");
        _keysPath = files is null ? plainKeys : Path.Combine(directory, "aether-node-routing-keys.sealed");
        _flagsPath = files is null ? plainFlags : Path.Combine(directory, "aether-node-flags.sealed");
        if (files is not null)
        {
            Adopt(files, plainKeys, _keysPath);
            Adopt(files, plainFlags, _flagsPath);
        }

        _routingKeys = Load<Dictionary<string, byte[]>>(_keysPath) ?? new();
        _flags = Load<Dictionary<string, bool>>(_flagsPath) ?? new();
    }

    public IReadOnlyDictionary<string, byte[]> GetPeerRoutingKeys()
    {
        lock (_gate) { return new Dictionary<string, byte[]>(_routingKeys); }
    }

    public void UpsertPeerRoutingKey(string tag, byte[] routingKey)
    {
        lock (_gate) { _routingKeys[tag] = routingKey; Persist(_keysPath, _routingKeys); }
    }

    public void RemovePeerRoutingKey(string tag)
    {
        lock (_gate) { if (_routingKeys.Remove(tag)) Persist(_keysPath, _routingKeys); }
    }

    public bool GetFlag(string key)
    {
        lock (_gate) { return _flags.TryGetValue(key, out var v) && v; }
    }

    public void SetFlag(string key, bool value)
    {
        lock (_gate) { _flags[key] = value; Persist(_flagsPath, _flags); }
    }

    // The node holds no contact list of its own — contacts live in a consumer app. The proxy directory
    // offers relaying only to mutual contacts, so with none it simply offers to no one, which is the
    // correct default for an identity/transport node.
    public IReadOnlyList<ProxyContact> GetContacts() => Array.Empty<ProxyContact>();

    private T? Load<T>(string path)
    {
        try
        {
            var text = _sealed is null ? (File.Exists(path) ? File.ReadAllText(path) : null) : _sealed.ReadText(path);
            return text is null ? default : JsonSerializer.Deserialize<T>(text);
        }
        catch { return default; }   // a corrupt (or changed) file must not stop the node — treat it as empty
    }

    private void Persist<T>(string path, T value)
    {
        try
        {
            var text = JsonSerializer.Serialize(value);
            if (_sealed is null) File.WriteAllText(path, text);
            else _sealed.WriteText(path, text);
        }
        catch { /* best effort; the in-memory copy stays authoritative for this run */ }
    }

    // A file kept in the clear before the lock, moved in. Unreadable, it is dropped rather than kept in the clear.
    private static void Adopt(SealedFiles files, string plain, string sealedPath)
    {
        try
        {
            if (File.Exists(plain) && !File.Exists(sealedPath)) files.Adopt(plain, sealedPath);
            else if (File.Exists(plain)) SealedFiles.Scrub(plain);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            // Best effort: the node starts either way, and learns the keys again inside its sessions.
        }
    }
}
