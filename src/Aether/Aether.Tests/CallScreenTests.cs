// SPDX-License-Identifier: MIT
using System.Text.Json;
using Aether.Shared.Cache;
using Aether.Shared.Services;
using AetherNetNodeService.Ipc;
using Xunit;

namespace Aether.Tests;

/// <summary>
/// Aether tells AetherNetService whether it has a camera, and its chat shows "Video call" only if it does. On the
/// release builds on AngelDust and PixieDust (9 December) the button never appeared: Aether reached the service before
/// its page had attached the camera, said it had none, and never said otherwise.
/// </summary>
public class CallScreenTests
{
    [Fact]
    public async Task The_service_hears_of_the_camera_once_the_page_attaches_it()
    {
        var service = new RecordingService();
        var camera = new CameraAttachedLater();
        await new CallScreen(service, camera).StartAsync();
        Assert.False(service.CameraPresent, "the camera was reported before the page had attached it");

        camera.Attach();

        var told = await WaitUntilAsync(() => service.CameraPresent);
        Assert.True(told, "the page attached the camera after Aether reached the service, and the service was never told");
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 50; i++)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }

        return condition();
    }

    /// <summary>A service already reached, keeping the last camera report it was given.</summary>
    private sealed class RecordingService : IServiceCall
    {
        private volatile bool _cameraPresent;

        public bool CameraPresent => _cameraPresent;

        public bool IsConnected => true;

        public event Action? Connected { add { } remove { } }

        public event Action<int, byte[]>? Told { add { } remove { } }

        public Task<byte[]> CallAsync(int code, byte[]? args = null, CancellationToken cancellationToken = default)
        {
            if (code == (int)NodeOp.AppVideoReport && args is not null)
            {
                using var report = JsonDocument.Parse(args);
                _cameraPresent = report.RootElement.GetProperty("isPresent").GetBoolean();
            }

            return Task.FromResult("{}"u8.ToArray());
        }

        public byte[] Call(int code, byte[]? args = null) => "{}"u8.ToArray();

        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>A camera the page attaches some time after the app has started, as MainLayout's first render does.</summary>
    private sealed class CameraAttachedLater : IVideoIo
    {
        private bool _attached;

        public bool IsPresent => _attached;

        public string? UnavailableReason => _attached ? null : "the page has not attached the camera yet";

        public bool IsRunning => false;

        public int MaxConcurrentStreams => 1;

        public event Action<CaptureState>? CaptureChanged { add { } remove { } }

        public event Action<byte[]>? FrameEncoded { add { } remove { } }

        public event Action? PresenceChanged;

        public void Attach()
        {
            _attached = true;
            PresenceChanged?.Invoke();
        }

        public Task<bool> EnsurePermissionAsync() => Task.FromResult(true);

        public Task<bool> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task StopAsync() => Task.CompletedTask;

        public void ShowRemote(bool visible)
        {
        }

        public void Play(string from, byte[] encodedFrame)
        {
        }

        public void Forget(string who)
        {
        }

        public void SwitchCamera()
        {
        }
    }
}
