// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using AetherNet.Identity;
using AetherNet.Security.Sync;
using Microsoft.Extensions.Logging;

namespace AetherNetNodeService.Host.Devices;

/// <summary>
/// The person's devices catching each other up: whenever two of them meet, each tells the other the person's devices
/// it knows and the ones cut off, until the other says it has them.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why.</b> A pairing tells the person's other devices once, at the time (<c>TellOfNewcomersAsync</c>). On 5 December
/// PixieDust's AetherNet was locked when the Redmi12 read AngelDust's code. AngelDust told PixieDust once; the mesh
/// handed that to the phone on the link — the Redmi12 — and called it sent; nothing told PixieDust again, and after it
/// unlocked and met both of them it still did not know the Redmi12. A device that is locked, switched off or away when
/// another is paired, or cut off, hears of it the next time it meets any of the person's devices.
/// </para>
/// <para>
/// <b>Sent is not received.</b> The mesh's word that a message went means only that a radio took it — possibly to
/// whichever phone it was linked with — so a device is caught up when it says so ("have", with what it was told), and
/// is told again until then.
/// </para>
/// <para>
/// <b>On whose word.</b> As for a pairing, each device listed carries this device's own signed link for it, and each
/// device cut off this device's own signed revocation. A device the other does not know yet introduces itself with the
/// links the person's devices signed for it, and is taken only if one of them is a device the other knows. A device cut
/// off is never learned from a list, so one that missed the revocation does not bring it back to the others.
/// </para>
/// </remarks>
public sealed partial class DevicePairing
{
    /// <summary>How long a device waits for another to say it has this one's list, before telling it again.</summary>
    public static readonly TimeSpan AskAgainAfter = TimeSpan.FromSeconds(20);

    /// <summary>The least time between two tellings to the same device, however often it is seen.</summary>
    public static readonly TimeSpan CatchUpEvery = TimeSpan.FromSeconds(30);

    private const string CutOffReason = "forgotten";

    // What each of the person's devices last said it has from this one, by its tag: a fingerprint of the list.
    private readonly ConcurrentDictionary<string, string> _theyHave = new(StringComparer.OrdinalIgnoreCase);

    // When each was last told, and what: news goes at once; the same list again not before CatchUpEvery.
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, string Have)> _lastTold = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _awaitingHave = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _catchingUp = new(StringComparer.OrdinalIgnoreCase);

    // What each last said it has, kept apart from the wait for it, so that an answer is never lost to a nudge.
    private readonly ConcurrentDictionary<string, string> _heardHave = new(StringComparer.OrdinalIgnoreCase);

    // Not a fingerprint: what wakes a telling that is waiting, because its device has just come back.
    private const string Nudge = "\u0000back";

    /// <summary>The least time between two wake-ups of the same telling: a radio announcing a link over and over must
    /// not turn into the list sent over and over.</summary>
    public static readonly TimeSpan NudgeEvery = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastNudge = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A radio linked with someone: if it is one of the person's devices, catch it up — and if it is already being told,
    /// tell it again now, not when the wait runs out: it was away, and is here. At most once every <see cref="NudgeEvery"/>.
    /// </summary>
    private void OnPeerLinked(string peer)
    {
        if (string.IsNullOrEmpty(peer)) return;
        if (_catchingUp.ContainsKey(peer) && _awaitingHave.TryGetValue(peer, out var waiting))
        {
            var now = _time.GetUtcNow();
            if (_lastNudge.TryGetValue(peer, out var last) && now - last < NudgeEvery) return;
            _lastNudge[peer] = now;
            waiting.TrySetResult(Nudge);
        }
        else
        {
            CatchUp(peer);
        }
    }

    /// <summary>
    /// Catch one of the person's devices up, unless it already has what this one would tell it, is being told now, or was
    /// told the very same less than <see cref="CatchUpEvery"/> ago. Anything else seen — a wire address, a contact — is not
    /// one of the person's devices, and is left alone.
    /// </summary>
    private void CatchUp(string peer)
    {
        if (string.IsNullOrEmpty(peer) || !_devices.Contains(peer)) return;
        var have = Fingerprint(peer);
        if (_theyHave.TryGetValue(peer, out var had) && had == have) return;

        var now = _time.GetUtcNow();
        if (_lastTold.TryGetValue(peer, out var last) && last.Have == have && now - last.At < CatchUpEvery) return;
        if (!_catchingUp.TryAdd(peer, 0)) return;

        _lastTold[peer] = (now, have);
        _ = Task.Run(() => TellUntilTheyHaveAsync(peer));
    }

    /// <summary>Tell one of the person's devices what this one knows, again every <see cref="AskAgainAfter"/>, until it says it has it.</summary>
    private async Task TellUntilTheyHaveAsync(string peer)
    {
        try
        {
            using var patience = new CancellationTokenSource(_answerWithin);
            while (!patience.IsCancellationRequested)
            {
                if (_devices.Find(peer) is null) return;   // cut off meanwhile
                var (wire, have) = await CatchUpWireAsync(peer, patience.Token).ConfigureAwait(false);
                if (_theyHave.TryGetValue(peer, out var had) && had == have) return;

                var answered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                _awaitingHave[peer] = answered;
                _log?.LogInformation("Telling {Peer} of the person's {Devices} other device(s) and {CutOff} cut off",
                    peer, wire.Devices?.Count ?? 0, wire.Revocations?.Count ?? 0);
                await SendUntilGoneAsync(peer, wire, patience.Token).ConfigureAwait(false);

                try
                {
                    await answered.Task.WaitAsync(_askAgainAfter, _time, patience.Token).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    // Not heard: the mesh may have handed it to another phone. Tell it again.
                }

                if (_heardHave.TryGetValue(peer, out var said) && said == have)
                {
                    _theyHave[peer] = have;
                    _log?.LogInformation("{Peer} has this device's list of the person's devices", peer);
                    return;
                }
            }

            _log?.LogInformation("{Peer} did not say it has this device's list; it is told again when it is next seen", peer);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "{Peer} could not be told of the person's devices", peer);
        }
        finally
        {
            _awaitingHave.TryRemove(peer, out _);
            _catchingUp.TryRemove(peer, out _);
        }
    }

    /// <summary>
    /// What this device tells another of the person's: every other device it knows, each with this device's signed link
    /// for it; every device cut off whose key it knows, each with this device's signed revocation; and itself, with the
    /// links the person's devices signed for it — and a fingerprint of the lists, which the other says back.
    /// </summary>
    private async Task<(Wire Wire, string Have)> CatchUpWireAsync(string peer, CancellationToken cancellationToken)
    {
        var myTag = (await _me.GetOrMintAsync(cancellationToken).ConfigureAwait(false)).Value;
        var myKey = await _me.GetPublicKeyAsync(cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow().ToUnixTimeMilliseconds();

        var devices = new List<WireDevice>();
        foreach (var device in _devices.All.Where(d => !Same(d.Tag, peer)))
        {
            var told = device;
            if (!device.Links.Any(l => Same(l.By, myTag)))
            {
                // This device's word, for the message only — nothing written here. Issued at the time it learned the
                // device, not now: the signature is the same bytes every time, so the other keeps it once, however often
                // it is told.
                var link = await SignLinkAsync(device.Tag, device.PublicKey, Math.Max(1, device.AddedAtMs), cancellationToken).ConfigureAwait(false);
                told = device with { Links = [.. device.Links, new Vouch(myTag, link)] };
            }

            devices.Add(WireDevice.From(told));
        }

        var revocations = new List<string>();
        foreach (var (tag, key, revokedAtMs) in _devices.RevokedWithKeys)
        {
            // Signed with the time it was first cut off, never now: a device the person paired again since must not take
            // an old cut-off for a new one.
            var at = revokedAtMs > 0 ? revokedAtMs : now;
            var body = DeviceRevocationCodec.SignedBody(tag, key, at, CutOffReason);
            var signature = await _me.SignAsync(body, cancellationToken).ConfigureAwait(false);
            revocations.Add(Convert.ToBase64String(
                DeviceRevocationCodec.Serialize(new DeviceRevocation(tag, key, at, CutOffReason, signature))));
        }

        var have = Fingerprint(peer);
        var wire = new Wire
        {
            Kind = "devices",
            Tag = myTag,
            Have = have,
            Devices = devices,
            Revocations = revocations.Count > 0 ? revocations : null,
            Self = new WireDevice
            {
                Tag = myTag,
                Key = Convert.ToBase64String(myKey),
                Name = _myName,
                Links = _devices.VouchingForMe.Select(v => new WireVouch { By = v.By, Link = Convert.ToBase64String(v.Link) }).ToList(),
            },
        };
        return (wire, have);
    }

    /// <summary>What this device would tell <paramref name="peer"/>, as a fingerprint: the devices listed and the ones cut off.</summary>
    private string Fingerprint(string peer)
    {
        var listed = _devices.All.Select(d => d.Tag).Where(t => !Same(t, peer)).Select(t => t.ToUpperInvariant()).Order(StringComparer.Ordinal);
        var cutOff = _devices.RevokedWithKeys.Select(r => r.Tag.ToUpperInvariant()).Order(StringComparer.Ordinal);
        var text = string.Join(',', listed) + "|" + string.Join(',', cutOff);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 12);
    }

    /// <summary>
    /// Another device's list of the person's devices. From one of them: learn what it vouches for, cut off what it signed
    /// off, and say so. From a device not known here: only if one of the person's devices known here vouches for it.
    /// </summary>
    private async Task OnDevicesAsync(string from, Wire wire)
    {
        var myTag = (await _me.GetOrMintAsync().ConfigureAwait(false)).Value;
        if (_devices.Find(from) is not { } by)
        {
            if (Introduced(from, wire.Self) is not { } introduced) return;
            by = introduced;
        }

        // Cut-offs first, so that nothing on the same list brings one back.
        foreach (var revocation in wire.Revocations ?? [])
        {
            if (FromBase64(revocation) is { } bytes) await ApplyRevocationAsync(from, by, bytes).ConfigureAwait(false);
        }

        if (_devices.Find(from) is null) return;   // the list cut this device off, or the one that sent it
        LearnListed(from, by, wire.Devices, myTag);

        using var patience = new CancellationTokenSource(_askAgainAfter);
        await SendUntilGoneAsync(from, new Wire { Kind = "have", Tag = myTag, Have = wire.Have ?? "" }, patience.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// A device not known here, introducing itself: kept when one of the person's devices known here signed a link for it
    /// — that device's word, as good as hearing of it from that device — and never when it was cut off.
    /// </summary>
    private OwnDevice? Introduced(string from, WireDevice? self)
    {
        if (self is null || !Same(self.Tag, from) || FromBase64(self.Key) is not { } key || !AetherNetTag.Verify(from, key))
        {
            _log?.LogWarning("{Peer}, which is not one of this person's devices, sent a list of them; ignored", from);
            return null;
        }

        if (_devices.IsRevoked(from))
        {
            _log?.LogWarning("{Peer} was cut off; its list is ignored", from);
            return null;
        }

        var vouches = (self.Links ?? [])
            .Select(l => (l.By, Link: FromBase64(l.Link)))
            .Where(l => l.Link is not null && _devices.Find(l.By) is { } voucher && Vouches(l.Link!, voucher.PublicKey, from, key))
            .Select(l => new Vouch(l.By, l.Link!))
            .ToList();
        if (vouches.Count == 0)
        {
            _log?.LogWarning("{Peer}, which no device of this person's known here vouches for, sent a list of them; ignored", from);
            return null;
        }

        _devices.Put(new OwnDevice(from, key, self.Name ?? "Device", _time.GetUtcNow().ToUnixTimeMilliseconds(), vouches));
        _log?.LogInformation("Learned {Device} ({Name}) from itself, on the word of {By}",
            from, self.Name, string.Join(", ", vouches.Select(v => v.By)));
        return _devices.Find(from);
    }

    /// <summary>Learn each device <paramref name="from"/> lists, on its own signed word for it; say so only for new ones.</summary>
    private void LearnListed(string from, OwnDevice by, IReadOnlyList<WireDevice>? listed, string myTag)
    {
        foreach (var device in listed ?? [])
        {
            if (Same(device.Tag, myTag)) continue;
            if (FromBase64(device.Key) is not { } key || !AetherNetTag.Verify(device.Tag, key)) continue;
            var vouches = (device.Links ?? [])
                .Where(l => Same(l.By, from))
                .Select(l => FromBase64(l.Link))
                .Where(l => l is not null && Vouches(l, by.PublicKey, device.Tag, key))
                .Select(l => new Vouch(from, l!))
                .ToList();
            if (vouches.Count == 0)
            {
                _log?.LogWarning("{Peer} listed {Device} without its signed word for it; ignored", from, device.Tag);
                continue;
            }

            var wasKnown = _devices.Contains(device.Tag);
            _devices.Put(new OwnDevice(device.Tag, key, device.Name ?? "Device", _time.GetUtcNow().ToUnixTimeMilliseconds(), vouches));
            if (!wasKnown && _devices.Contains(device.Tag))   // not kept when it was cut off
                _log?.LogInformation("Learned {Device} ({Name}) from {Peer}", device.Tag, device.Name, from);
        }
    }

    /// <summary>Another device says what it has from this one: if it is what this one told it, it is caught up.</summary>
    private void OnHave(string from, Wire wire)
    {
        _heardHave[from] = wire.Have ?? "";
        if (_awaitingHave.TryGetValue(from, out var answered)) answered.TrySetResult(wire.Have ?? "");
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
