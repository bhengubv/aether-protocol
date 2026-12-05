// SPDX-License-Identifier: MIT

using System.Text.Json;
using System.Text.Json.Serialization;
using AetherNet.Identity;
using Microsoft.Extensions.Logging;
using Aware = AetherNet.Aware;

namespace AetherNetNodeService.Help;

/// <summary>
/// What Quiet help must not forget, in one small JSON file beside the identity: the person's help key, the guardians
/// they chose, and the options they set. It is the person's own file in the node's own directory — the same place the
/// identity itself lives, which the system sandboxes to this service — and in AetherNetService it is sealed with the
/// data key that only the device's own lock opens.
/// </summary>
public sealed class HelpStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _path;
    private readonly ILogger? _log;
    private readonly object _gate = new();
    private Saved _saved;

    /// <param name="directory">AetherNetService's own directory.</param>
    /// <param name="log">Where it says what went wrong.</param>
    /// <param name="files">
    /// The files sealed with AetherNetService's data key. The help key is the one only the person's guardians hold, so
    /// it is kept sealed; a file kept in the clear before the lock is moved in on the first start. Null keeps it in the
    /// clear (tests).
    /// </param>
    public HelpStore(string directory, ILogger<HelpStore>? log = null, AetherNetNodeService.Host.SealedFiles? files = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        _log = log;
        _sealed = files;
        var plain = Path.Combine(directory, "quiet-help.json");
        _path = files is null ? plain : Path.Combine(directory, "quiet-help.sealed");
        if (files is not null) Adopt(files, plain, _path, log);
        _saved = Read(_path, files, log);
    }

    private readonly AetherNetNodeService.Host.SealedFiles? _sealed;

    /// <summary>The key only this person's guardians hold. Minted the first time it is asked for.</summary>
    public Aware.HelpKey Key
    {
        get
        {
            lock (_gate)
            {
                if (_saved.Key is { Length: Aware.HelpKey.Length } bytes)
                {
                    return Aware.HelpKey.FromBytes(bytes);
                }

                var key = Aware.HelpKey.Create();
                _saved = _saved with { Key = key.ToBytes() };
                Write();
                return key;
            }
        }
    }

    /// <summary>The guardians this person chose, in the order they chose them.</summary>
    public IReadOnlyList<HelpGuardian> Guardians
    {
        get
        {
            lock (_gate)
            {
                var saved = _saved.Guardians ?? [];
                var list = new List<HelpGuardian>(saved.Length);
                foreach (var g in saved)
                {
                    if (AetherNetTag.TryParse(g.Tag, out var tag))
                    {
                        list.Add(new HelpGuardian(tag, g.Name ?? string.Empty, (HelpAlert)g.Alert));
                    }
                }

                return list;
            }
        }
    }

    public HelpTriggers Triggers
    {
        get
        {
            lock (_gate)
            {
                var t = _saved.Triggers;
                return t is null
                    ? new HelpTriggers()
                    : new HelpTriggers((HelpTrigger)t.Enabled, t.PowerPresses, t.PowerWindowMs, t.ShakeThreshold,
                        t.ShakeCount, t.ShakeWindowMs, t.HoldSeconds);
            }
        }
    }

    public HelpAdvertForm Advert
    {
        get
        {
            lock (_gate)
            {
                return Enum.IsDefined(typeof(HelpAdvertForm), _saved.Advert)
                    ? (HelpAdvertForm)_saved.Advert
                    : HelpAdvertForm.AetherNet128Pair;
            }
        }
    }

    /// <summary>
    /// Remember the guardians this person chose. A set that differs from the one before gets a new key, so a guardian
    /// taken off reads nothing sent afterwards. True when the key changed and the guardians need the new one.
    /// </summary>
    public bool SetGuardians(IReadOnlyList<HelpGuardian> guardians)
    {
        ArgumentNullException.ThrowIfNull(guardians);
        lock (_gate)
        {
            var next = new SavedGuardian[guardians.Count];
            for (var i = 0; i < next.Length; i++)
            {
                var g = guardians[i];
                next[i] = new SavedGuardian(g.Tag.Value ?? string.Empty, g.Name, (int)g.Alert);
            }

            var whoChanged = !Same(_saved.Guardians ?? [], next);
            _saved = _saved with { Guardians = next };
            if (whoChanged)
            {
                // A new key, because the set of people who may read this person's messages has changed.
                _saved = _saved with { Key = Aware.HelpKey.Create().ToBytes() };
            }

            Write();
            return whoChanged;
        }
    }

    public void SetOptions(HelpTriggers triggers, HelpAdvertForm advert)
    {
        ArgumentNullException.ThrowIfNull(triggers);
        lock (_gate)
        {
            _saved = _saved with
            {
                Triggers = new SavedTriggers((int)triggers.Enabled, triggers.PowerPresses, triggers.PowerWindowMs,
                    triggers.ShakeThreshold, triggers.ShakeCount, triggers.ShakeWindowMs, triggers.HoldSeconds),
                Advert = (int)advert,
            };
            Write();
        }
    }

    /// <summary>Only the tags and the alert styles matter: a rename is not a change of who may read.</summary>
    private static bool Same(SavedGuardian[] a, SavedGuardian[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }
        for (var i = 0; i < a.Length; i++)
        {
            if (!string.Equals(a[i].Tag, b[i].Tag, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    // The file kept in the clear before the lock, moved in: sealed, read back, and the plain one overwritten.
    private static void Adopt(AetherNetNodeService.Host.SealedFiles files, string plain, string sealedPath, ILogger? log)
    {
        try
        {
            if (File.Exists(plain) && !File.Exists(sealedPath)) files.Adopt(plain, sealedPath);
            else if (File.Exists(plain)) AetherNetNodeService.Host.SealedFiles.Scrub(plain);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.Cryptography.CryptographicException)
        {
            log?.LogWarning(ex, "Quiet help settings kept in the clear could not be sealed");
        }
    }

    private static Saved Read(string path, AetherNetNodeService.Host.SealedFiles? files, ILogger? log)
    {
        try
        {
            var text = files is null ? (File.Exists(path) ? File.ReadAllText(path) : null) : files.ReadText(path);
            if (text is not null)
            {
                return JsonSerializer.Deserialize<Saved>(text, Json) ?? new Saved();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException
            or System.Security.Cryptography.CryptographicException)
        {
            // Unreadable: start again rather than refuse to run. A new key means guardians need it again, which the
            // app shows, and that is better than a person who cannot ask for help at all.
            log?.LogWarning(ex, "Quiet help settings could not be read; starting again from nothing");
        }

        return new Saved();
    }

    private void Write()
    {
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var text = JsonSerializer.Serialize(_saved, Json);
            if (_sealed is null) File.WriteAllText(_path, text);
            else _sealed.WriteText(_path, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.LogWarning(ex, "Quiet help settings could not be saved");
        }
    }

    private sealed record Saved(
        byte[]? Key = null,
        SavedGuardian[]? Guardians = null,
        SavedTriggers? Triggers = null,
        int Advert = (int)HelpAdvertForm.AetherNet128Pair);

    private sealed record SavedGuardian(string Tag, string Name, int Alert);

    private sealed record SavedTriggers(
        int Enabled, int PowerPresses, int PowerWindowMs, double ShakeThreshold, int ShakeCount, int ShakeWindowMs,
        int HoldSeconds);
}
