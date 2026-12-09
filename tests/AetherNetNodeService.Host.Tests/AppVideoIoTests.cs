// SPDX-License-Identifier: MIT

using AetherNetNodeService.Host.Tests.Fakes;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// The app's camera as a call in the service sees it: a start is asked of the app and its answer is the answer; with
/// no app to ask it is a no rather than a wait; what the app reports and encodes reaches the call; and only the call
/// holding the camera can put it down.
/// </summary>
public class AppVideoIoTests
{
    [Fact]
    public async Task A_start_is_what_the_app_answers()
    {
        var camera = new AppVideoIo();
        camera.StartAsked += id => camera.Answer(id, true);

        Assert.True(await camera.StartAsync());
    }

    [Fact]
    public async Task A_camera_the_app_could_not_open_is_a_no()
    {
        var camera = new AppVideoIo();
        camera.StartAsked += id => camera.Answer(id, false);

        Assert.False(await camera.StartAsync());
    }

    [Fact]
    public async Task With_no_app_to_ask_a_start_is_a_no_at_once()
    {
        var camera = new AppVideoIo();

        Assert.False(await camera.StartAsync().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task An_answer_for_another_ask_does_not_answer_this_one()
    {
        var camera = new AppVideoIo();
        var asked = new TaskCompletionSource<int>();
        camera.PermissionAsked += id => asked.TrySetResult(id);

        var permission = camera.EnsurePermissionAsync();
        var id = await asked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        camera.Answer(id + 1000, true);
        Assert.False(permission.IsCompleted);

        camera.Answer(id, true);
        Assert.True(await permission.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void What_the_app_reports_is_what_the_call_sees_and_a_change_is_said_once()
    {
        var camera = new AppVideoIo();
        var changes = new List<CaptureState>();
        camera.CaptureChanged += changes.Add;

        camera.Report(true, null, (int)CaptureState.Capturing, 4, 400_000, 90, 1280, 720);
        camera.Report(true, null, (int)CaptureState.Capturing, 4, 400_000, 90, 1280, 720);

        Assert.Equal([CaptureState.Capturing], changes);
        Assert.True(camera.IsPresent);
        Assert.Null(camera.UnavailableReason);
        Assert.True(camera.IsRunning);
        Assert.Equal(4, camera.MaxConcurrentStreams);
        Assert.Equal(90, camera.CaptureRotation);
    }

    [Fact]
    public void Before_the_app_says_anything_there_is_no_camera_and_it_says_why()
    {
        var camera = new AppVideoIo();

        Assert.False(camera.IsPresent);
        Assert.False(string.IsNullOrEmpty(camera.UnavailableReason));
    }

    [Fact]
    public void A_frame_from_the_app_reaches_the_call()
    {
        var camera = new AppVideoIo();
        byte[]? sent = null;
        camera.FrameEncoded += frame => sent = frame;

        camera.Frame([1, 2, 3]);

        Assert.Equal(new byte[] { 1, 2, 3 }, sent);
    }

    [Fact]
    public async Task Only_the_call_holding_the_camera_can_put_it_down()
    {
        var camera = new AppVideoIo();
        var stops = 0;
        camera.StopAsked += () => stops++;
        object oneToOne = new(), group = new();

        Assert.True(camera.Claim(group));
        Assert.False(camera.Claim(oneToOne));

        await camera.ReleaseAsync(oneToOne);
        Assert.Equal(0, stops);

        await camera.ReleaseAsync(group);
        Assert.Equal(1, stops);
    }
    /// <summary>
    /// AngelDust and PixieDust, 9 December: Aether said it had a camera after first saying it had none, and nothing in the
    /// service changed for anyone showing calls, so the chat kept "no camera" and never offered a video call.
    /// </summary>
    [Fact]
    public void The_app_saying_it_now_has_a_camera_reaches_whoever_shows_calls()
    {
        var camera = new AppVideoIo();
        var calls = new CallService(new FakeIdentity(), new FakeSignalProtocol(), new HeardAudio(), camera,
            radio: new FakeRadioMesh(new FakeIdentity().AetherTag));
        var told = 0;
        calls.Changed += () => told++;

        camera.Report(true, null, 0, 1, 0, 0, 1280, 720);

        Assert.True(calls.HasCamera, "the service does not hold the camera the app reported");
        Assert.True(told > 0, "the app's camera arrived and nobody showing calls was told");
    }

    private sealed class HeardAudio : IAudioIo
    {
        public bool IsPresent => true;
        public bool IsAvailable => true;
        public string? UnavailableReason => null;
        public bool IsRunning => false;
        public bool SpeakerphoneOn { get; set; }
        public bool CanSwitchSpeaker => true;

        public event Action<short[]>? FrameCaptured;

        public void StartRinging(string callerTag) { }
        public void StopRinging() { }
        public void HoldCall(string? peerTag) { }
        public void ReleaseCall() { }
        public Task<bool> EnsurePermissionAsync() => Task.FromResult(true);
        public Task<bool> StartAsync(int s, int f, CancellationToken ct = default) => Task.FromResult(true);
        public void Play(short[] pcm) { }
        public Task StopAsync() { _ = FrameCaptured; return Task.CompletedTask; }
    }
}
