// SPDX-License-Identifier: MIT

using AetherNet.Rendezvous;

namespace AetherNet.Mesh;

/// <summary>
/// Meeting one device by a rendezvous made for one occasion — a pairing — for a while, on every Wi-Fi way the phone has:
/// device to device over Wi-Fi Direct, and the network both may be on.
/// </summary>
/// <remarks>
/// <para>
/// A contact is met on the Circle's radios, which are worked out from the contact list. A pairing is between two devices
/// that are not each other's contacts — the one being added has none at all — so it is met here instead, at a
/// rendezvous only the two of them can work out (a pairing's comes from the code one shows and the other reads).
/// </para>
/// <para>
/// Wi-Fi Direct needs no router: a router is someone else's box, and two devices in the same room do not need one to
/// find each other (the owner's word, 2026-12-04: device to device, over Wi-Fi Direct and Wi-Fi Aware, and the network
/// both are on as the third way). Wi-Fi Aware already finds every phone near it that has it; meeting by a rendezvous on
/// it, as here, is still to come.
/// </para>
/// </remarks>
public interface IOneOffMeetings
{
    /// <summary>Meet there, for up to <paramref name="forHowLong"/>.</summary>
    void Meet(Meeting meeting, TimeSpan forHowLong);

    /// <summary>The occasion is over: stop meeting there.</summary>
    void End(Meeting meeting);
}

/// <summary>
/// The phone's one-off meetings: Wi-Fi Direct device to device where it is switched on, and the network both are on
/// where Wi-Fi is.
/// </summary>
/// <param name="mesh">The phone's radios: the network meeting is theirs (it checks the Wi-Fi switch itself).</param>
/// <param name="wifiDirect">What holds the phone's Wi-Fi Direct radio; null where there is none.</param>
/// <param name="switches">The person's radio switches; Wi-Fi Direct is used only while it is on.</param>
public sealed class OneOffMeetings(IRadioMesh mesh, FastRadioService? wifiDirect, IRadioSwitches? switches = null) : IOneOffMeetings
{
    /// <inheritdoc />
    public void Meet(Meeting meeting, TimeSpan forHowLong)
    {
        mesh.MeetPeer(meeting);
        if (wifiDirect is not null && (switches?.IsOn("Wi-Fi Direct") ?? true)) wifiDirect.MeetFor(meeting, forHowLong);
    }

    /// <inheritdoc />
    public void End(Meeting meeting) => wifiDirect?.EndMeeting(meeting);
}
