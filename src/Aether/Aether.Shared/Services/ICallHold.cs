// SPDX-License-Identifier: MIT

namespace Aether.Shared.Services;

/// <summary>
/// Keeping a call's microphone while Aether is not on the screen.
/// </summary>
/// <remarks>
/// <para>
/// The call's sound is AetherNetService's, and AetherNetService holds the call open with a foreground service of its own.
/// Android lets that service record only when an app on the screen started it, and AetherNetService never has the screen:
/// started by itself, it was refused the microphone, and the call went silent whenever Aether was not in front. Measured on
/// PixieDust (2026-12-12), 17 seconds of nothing with Aether sent to the home screen; and a call on 10 December was silent
/// for 19 minutes. So Aether starts it too, while it is on the screen, and from then the call keeps the microphone
/// wherever the person goes.
/// </para>
/// <para>
/// Android only, where the phone is the one keeping the microphone from a service off the screen; elsewhere there is none.
/// </para>
/// </remarks>
public interface ICallHold
{
    /// <summary>
    /// Ask AetherNetService to hold the call, microphone and all. False when Aether is not on the screen (the one time
    /// Android lets it), or when the phone or an older AetherNetService would not take it.
    /// </summary>
    bool Hold();

    /// <summary>Aether is back on the screen.</summary>
    event Action? Back;
}
