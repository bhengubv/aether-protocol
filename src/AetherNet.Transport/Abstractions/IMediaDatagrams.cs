// SPDX-License-Identifier: MIT

namespace AetherNet.Transport.Abstractions;

/// <summary>
/// A transport that can carry a call's speech and pictures as datagrams beside its connections, to a peer that has
/// shown it hears them (<see cref="AetherNet.Transport.Datagrams.MediaDatagramChannel"/>). Everything else, and media
/// to a peer that has not, goes over the connection as before.
/// </summary>
public interface IMediaDatagrams
{
    /// <summary>Whether speech and pictures to this peer may go as datagrams now.</summary>
    bool CanSendMedia(string peer);

    /// <summary>Send one packet of speech (<paramref name="speech"/>) or picture as datagrams; false sends it over the connection.</summary>
    bool SendMedia(string peer, byte[] packet, bool speech);
}
