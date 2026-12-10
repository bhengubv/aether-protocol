// SPDX-License-Identifier: MIT
using Aether.Shared.Cache;
using Fluxor;
using Microsoft.Extensions.Logging;

namespace Aether.Shared.State.Said;

/// <summary>Asking AetherNetService what a class holds, off the screen's thread, and bringing its answer back.</summary>
/// <remarks>
/// <para>
/// Asking again while an answer is on its way does not ask twice: it asks once more after that answer, so a page that
/// does five things in a row costs two reads, and the last read is always one made after the last thing it did.
/// </para>
/// <para>
/// An answer that says what the last one said is not dispatched. Nothing changed, so nothing redraws, and a page that
/// asks something while it draws cannot set off draw, ask, answer, draw for as long as it is open.
/// </para>
/// </remarks>
public sealed class SaidEffects(IServiceCall line, ServiceMenu? menu = null, ILogger<SaidEffects>? log = null)
{
    // Per class: whether a read is on its way, and whether another is wanted after it.
    private readonly Dictionary<AetherNetNodeService.Ipc.NodeOp, bool> _asking = new();

    // Per class: the last answer dispatched, so the same answer again is not.
    private readonly Dictionary<AetherNetNodeService.Ipc.NodeOp, byte[]> _answered = new();

    /// <summary>Forgotten: the next answer is dispatched whatever it says, because the state no longer holds it.</summary>
    [EffectMethod]
    public Task OnForget(ForgetSaidAction action, IDispatcher dispatcher)
    {
        lock (_answered)
        {
            if (action.Changed is { } changed) _answered.Remove(changed);
            else _answered.Clear();
        }

        return Task.CompletedTask;
    }

    /// <summary>What the service holds for one class now.</summary>
    [EffectMethod]
    public async Task OnAsk(AskSaidAction action, IDispatcher dispatcher)
    {
        if (!SaidRegistry.ByChanged.TryGetValue(action.Changed, out var entry)) return;

        lock (_asking)
        {
            if (_asking.ContainsKey(entry.Changed))
            {
                _asking[entry.Changed] = true;
                return;
            }

            _asking[entry.Changed] = false;
        }

        while (true)
        {
            try
            {
                var body = await line.CallAsync((int)entry.Get).ConfigureAwait(false);
                bool same;
                lock (_answered)
                {
                    same = _answered.TryGetValue(entry.Changed, out var before) && before.AsSpan().SequenceEqual(body);
                    _answered[entry.Changed] = body;
                }

                if (!same && SaidRegistry.Read(entry, body) is { } said)
                {
                    dispatcher.Dispatch(new SaidAction(entry.Changed, said));

                    // The class's own listeners hear that it changed, as they hear a push: a page that builds its rows
                    // when it hears the class builds them from this answer too.
                    menu?.Forward(entry.Changed, body);
                }
            }
            catch (Exception ex)
            {
                // Not reached yet, or it said no: the screen keeps what it had, and the next push or reconnect says more.
                log?.LogInformation("could not ask AetherNetService what {Op} holds: {Why}", entry.Get, ex.Message);
            }

            lock (_asking)
            {
                if (!_asking[entry.Changed])
                {
                    _asking.Remove(entry.Changed);
                    return;
                }

                _asking[entry.Changed] = false;
            }
        }
    }
}
