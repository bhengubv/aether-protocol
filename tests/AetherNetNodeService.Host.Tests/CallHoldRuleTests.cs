// SPDX-License-Identifier: MIT

using Xunit;
using CallHoldRule = AetherNetNodeService.Android.CallHoldRule;
using Step = AetherNetNodeService.Android.CallHoldRule.Step;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// What the call's foreground service does each time it is started (<see cref="CallHoldRule"/>): it asks for the microphone
/// while the call has none, keeps the microphone once it has it, and lets go when there is no call.
/// </summary>
/// <remarks>
/// PixieDust, 2026-12-12: AetherNetService's own start of the call's service was refused the microphone, and the call was
/// silent the whole time Aether was off the screen. Aether now starts it too, from the screen, and nothing after that may
/// drop the call back to the link alone.
/// </remarks>
public sealed class CallHoldRuleTests
{
    [Fact]
    public void A_call_with_no_microphone_yet_asks_for_it()
        => Assert.Equal(Step.HoldTheMicrophone, CallHoldRule.OnStart(callIsOn: true, holdsMicrophone: false));

    [Fact]
    public void A_call_that_holds_the_microphone_keeps_it_at_every_start_after()
        => Assert.Equal(Step.KeepIt, CallHoldRule.OnStart(callIsOn: true, holdsMicrophone: true));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_start_with_no_call_on_lets_go(bool holdsMicrophone)
        => Assert.Equal(Step.LetGo, CallHoldRule.OnStart(callIsOn: false, holdsMicrophone));

    [Fact]
    public void Refused_the_microphone_a_service_not_yet_in_the_foreground_takes_the_link_alone()
        => Assert.True(CallHoldRule.TakeTheLinkAlone(inForeground: false));

    [Fact]
    public void Refused_the_microphone_a_service_already_holding_the_link_keeps_it_as_it_is()
        => Assert.False(CallHoldRule.TakeTheLinkAlone(inForeground: true));

    [Fact]
    public void The_node_holding_its_call_starts_the_service_only_while_the_microphone_is_not_held()
    {
        Assert.True(CallHoldRule.NodeStarts(holdsMicrophone: false));
        Assert.False(CallHoldRule.NodeStarts(holdsMicrophone: true));
    }
}
