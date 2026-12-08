// SPDX-License-Identifier: MIT
using AetherNet.Dtn;
using AetherNet.Models;
using AetherNet.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetherNetService;

/// <summary>
/// The node's store and forward, carrying at once. The carrier scans when a phone links and every 45 seconds, so a
/// message kept while a phone that will meet its recipient is already linked waited for the next scan, and the two had
/// often parted by then. Here a message kept for somebody, or taken on to carry, goes out to whoever is linked now.
/// Scans take turns, so a message is not copied twice to one phone by two scans at once.
/// </summary>
internal sealed class CarryAtOnce(IDtnService inner, ILogger<CarryAtOnce>? log = null) : IDtnService
{
    private readonly ILogger _log = log ?? (ILogger)NullLogger.Instance;
    private readonly SemaphoreSlim _scanning = new(1, 1);

    public event EventHandler<DtnDeliveryReceipt>? BundleDelivered
    {
        add => inner.BundleDelivered += value;
        remove => inner.BundleDelivered -= value;
    }

    public event EventHandler<DtnBundleReceivedEventArgs>? BundleReceived
    {
        add => inner.BundleReceived += value;
        remove => inner.BundleReceived -= value;
    }

    public async Task<DtnBundle> CreateBundleAsync(string recipientUhid, byte[] encryptedPayload,
        BundlePriority priority = BundlePriority.Normal, string? recipientLastGeohash = null,
        CancellationToken cancellationToken = default)
    {
        var bundle = await inner.CreateBundleAsync(recipientUhid, encryptedPayload, priority, recipientLastGeohash,
            cancellationToken).ConfigureAwait(false);
        CarryNow();
        return bundle;
    }

    public async Task HandleAsync(MeshPacket packet, CancellationToken cancellationToken = default)
    {
        await inner.HandleAsync(packet, cancellationToken).ConfigureAwait(false);
        if (packet.Type == PacketType.DtnBundle) CarryNow();
    }

    public async Task RunDeliveryScanAsync(CancellationToken cancellationToken = default)
    {
        await _scanning.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await inner.RunDeliveryScanAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _scanning.Release();
        }
    }

    public Task<int> ExpireStaleAsync(CancellationToken cancellationToken = default)
        => inner.ExpireStaleAsync(cancellationToken);

    public Task<IReadOnlyList<DtnBundle>> GetActiveBundlesAsync(CancellationToken cancellationToken = default)
        => inner.GetActiveBundlesAsync(cancellationToken);

    public Task ForgetBundleAsync(Guid bundleId, CancellationToken cancellationToken = default)
        => inner.ForgetBundleAsync(bundleId, cancellationToken);

    private void CarryNow() => _ = Task.Run(async () =>
    {
        try
        {
            await RunDeliveryScanAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not carry what was just kept");
        }
    });
}
