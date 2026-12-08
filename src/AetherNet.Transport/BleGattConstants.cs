// SPDX-License-Identifier: MIT

namespace AetherNet.Transport;

/// <summary>
/// Fixed GATT UUIDs for the Aether mesh BLE transport.
///
/// The UUID base is random on purpose. It used to spell "aether" in its first six octets, which told
/// any BLE scanner whose software a phone runs; a node says nothing about that on the air.
///
///   Service  : 59a7a8cf-87a8-0001-0000-000000000000  (type=service)
///   TX char  : 59a7a8cf-87a8-0002-0000-000000000000  (central → peripheral write)
///   RX char  : 59a7a8cf-87a8-0003-0000-000000000000  (peripheral → central notify)
/// </summary>
public static class BleGattConstants
{
    /// <summary>Primary Aether mesh GATT service UUID.</summary>
    public static readonly Guid ServiceUuid = new("59a7a8cf-87a8-0001-0000-000000000000");

    /// <summary>
    /// TX characteristic UUID — the central (Windows/desktop) writes
    /// Aether wire-format packets here.  Write-without-response for low latency.
    /// </summary>
    public static readonly Guid TxCharacteristic = new("59a7a8cf-87a8-0002-0000-000000000000");

    /// <summary>
    /// RX characteristic UUID — the peripheral (phone) notifies the central
    /// with response packets.  Notify-only (no read).
    /// </summary>
    public static readonly Guid RxCharacteristic = new("59a7a8cf-87a8-0003-0000-000000000000");

    /// <summary>
    /// Standard Bluetooth SIG Client Characteristic Configuration Descriptor (CCCD).
    /// Must be written with 0x0001 to enable notifications on <see cref="RxCharacteristic"/>.
    /// </summary>
    public static readonly Guid CccdUuid = new("00002902-0000-1000-8000-00805f9b34fb");

    /// <summary>
    /// Human-readable Aether local name included in BLE advertisements.
    /// Scanners will see "Aether" before resolving the service UUID.
    /// </summary>
    public const string LocalName = "Aether";
}
