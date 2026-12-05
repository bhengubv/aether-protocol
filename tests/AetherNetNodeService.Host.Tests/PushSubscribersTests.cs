// SPDX-License-Identifier: MIT

using Xunit;
using PushBackoff = AetherNetNodeService.Android.PushBackoff;
using PushCaller = AetherNetNodeService.Android.PushCaller;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// Every app binds AetherNetService with the same intent and gets the same binder, and each app process that subscribes
/// on it has pushes of its own (<see cref="AetherNetNodeService.Android.PushSubscribers{T}"/>). The binder held one
/// subscription: the app that subscribed last took the pushes from the one before, and when it died its callback stayed,
/// woken by every other app's call. On AngelDust (2026-12-04) the service pushed into a dead app about twice a second for
/// three and a half hours, and then aborted on one of the threads doing it.
/// </summary>
public class PushSubscribersTests
{
    private static readonly PushCaller TxtMe = new(10_195, 14_633);
    private static readonly PushCaller Aether = new(10_455, 21_870);

    /// <summary>One subscription, with the wait after a failed push that AetherNetService keeps for it.</summary>
    private sealed class Subscription
    {
        public PushBackoff Backoff { get; } = new();
    }

    private static AetherNetNodeService.Android.PushSubscribers<Subscription> Subscribers() => new();

    [Fact]
    public void Two_apps_that_subscribe_each_keep_their_own()
    {
        var subscribers = Subscribers();
        var txtMe = new Subscription();
        var aether = new Subscription();

        Assert.Null(subscribers.Add(TxtMe, txtMe));
        Assert.Null(subscribers.Add(Aether, aether));   // with one subscription to share, this took TxtMe's

        Assert.Same(txtMe, subscribers.Of(TxtMe));
        Assert.Same(aether, subscribers.Of(Aether));
        Assert.Equal(2, subscribers.Count);
    }

    [Fact]
    public void Two_processes_of_one_app_each_keep_their_own()
    {
        var subscribers = Subscribers();
        var main = new Subscription();
        var other = new Subscription();
        var otherProcess = TxtMe with { Pid = 14_700 };

        subscribers.Add(TxtMe, main);
        subscribers.Add(otherProcess, other);

        Assert.Same(main, subscribers.Of(TxtMe));
        Assert.Same(other, subscribers.Of(otherProcess));
    }

    [Fact]
    public void An_app_that_subscribes_again_replaces_its_own_and_nobody_elses()
    {
        var subscribers = Subscribers();
        var first = new Subscription();
        var second = new Subscription();
        var txtMe = new Subscription();
        subscribers.Add(Aether, first);
        subscribers.Add(TxtMe, txtMe);

        Assert.Same(first, subscribers.Add(Aether, second));

        Assert.Same(second, subscribers.Of(Aether));
        Assert.Same(txtMe, subscribers.Of(TxtMe));
        Assert.Equal(2, subscribers.Count);
    }

    [Fact]
    public void An_app_that_unsubscribes_takes_only_its_own_away()
    {
        var subscribers = Subscribers();
        var aether = new Subscription();
        var txtMe = new Subscription();
        subscribers.Add(Aether, aether);
        subscribers.Add(TxtMe, txtMe);

        Assert.Same(aether, subscribers.Remove(Aether));
        Assert.Null(subscribers.Remove(Aether));   // nothing left of it to take

        Assert.Null(subscribers.Of(Aether));
        Assert.Same(txtMe, subscribers.Of(TxtMe));
    }

    [Fact]
    public void An_app_that_has_gone_is_dropped_and_nobody_else()
    {
        var subscribers = Subscribers();
        var aether = new Subscription();
        var txtMe = new Subscription();
        subscribers.Add(Aether, aether);
        subscribers.Add(TxtMe, txtMe);

        Assert.True(subscribers.Remove(Aether, aether));

        Assert.Null(subscribers.Of(Aether));
        Assert.Same(txtMe, subscribers.Of(TxtMe));
        Assert.Equal(1, subscribers.Count);
    }

    [Fact]
    public void The_death_notice_of_a_subscription_already_replaced_drops_nothing()
    {
        var subscribers = Subscribers();
        var old = new Subscription();
        var current = new Subscription();
        subscribers.Add(Aether, old);
        subscribers.Add(Aether, current);

        Assert.False(subscribers.Remove(Aether, old));

        Assert.Same(current, subscribers.Of(Aether));
    }

    [Fact]
    public void Another_apps_calls_do_not_wake_the_pushes_of_an_app_that_has_died()
    {
        var subscribers = Subscribers();
        subscribers.Add(Aether, new Subscription());   // killed: every push to it fails
        subscribers.Add(TxtMe, new Subscription());    // running, and calling in every two seconds
        var triedAether = 0;
        var triedTxtMe = 0;

        // A push every 375 ms for an hour, as on AngelDust. A call wakes the caller's own pushes, and only those.
        for (long now = 0; now < 3_600_000; now += 125)
        {
            if (now % 2_000 == 0) subscribers.Of(TxtMe)?.Backoff.Woke();
            if (now % 375 != 0) continue;

            if (subscribers.Of(Aether) is { } aether && aether.Backoff.MayTry(now))
            {
                triedAether++;
                aether.Backoff.Failed(now);
            }

            if (subscribers.Of(TxtMe) is { } txtMe && txtMe.Backoff.MayTry(now))
            {
                triedTxtMe++;
                txtMe.Backoff.Delivered();
            }
        }

        // 5 + 10 + 20 + 40 seconds, then once a minute: about 63 in the hour. Woken by each of TxtMe's calls, as the one
        // shared subscription was, it would have been tried after every one of them: 1,800 times.
        Assert.InRange(triedAether, 60, 64);
        Assert.Equal(9_600, triedTxtMe);   // and TxtMe gets every push
    }
}
