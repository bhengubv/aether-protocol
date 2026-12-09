// SPDX-License-Identifier: MIT
using System.Text;
using AetherNet.Protocol;
using Xunit;

using Microsoft.Extensions.DependencyInjection;

namespace AetherNetService.Tests;

/// <summary>
/// What two phones' nodes put on the air once they have talked.
/// </summary>
/// <remarks>
/// The privacy design: a device's identity — its AetherTag — is never on the wire in clear, only inside an established
/// Signal session; on the wire, nodes use rotating addresses (AppInfo/AetherNet/PRIVACY_HARDENING_DESIGN.md T2, threat
/// model #1, CRITICAL; IDENTITY_AND_DATA_SOVEREIGNTY.md). The frames are read where the radio mesh hands them to the
/// radio, after the mesh has put rotating addresses where it can.
/// </remarks>
public class WhatTheWireCarriesTests
{
    [Fact]
    public async Task Once_two_phones_have_talked_their_messages_name_neither_of_them()
    {
        using var root = new TempRoot();
        await using var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        var inbox = new Inbox();
        using var listening = b.Node.Subscribe(inbox);
        Phone.Meet(a, b);

        await a.Node.SendAsync(b.Address, Encoding.UTF8.GetBytes("first"), Guid.NewGuid());
        Assert.True(await Wait.UntilAsync(() => inbox.Has("first")), "the first message never arrived");
        await Task.Delay(TimeSpan.FromSeconds(1));   // whatever the two still say to each other after it
        a.Air.OnTheAir.Clear();
        b.Air.OnTheAir.Clear();

        await a.Node.SendAsync(b.Address, Encoding.UTF8.GetBytes("second"), Guid.NewGuid());
        Assert.True(await Wait.UntilAsync(() => inbox.Has("second")), "the second message never arrived");
        await Task.Delay(TimeSpan.FromSeconds(1));   // and the receipt

        var frames = a.Air.OnTheAir.Concat(b.Air.OnTheAir).ToList();
        var naming = frames.Select(f => WhoItNames(f, a.Tag, b.Tag)).OfType<string>().ToList();

        Assert.True(naming.Count == 0,
            $"{naming.Count} of the {frames.Count} frames on the air name a phone in clear:\n  " +
            string.Join("\n  ", naming));
    }

    /// <summary>Null if the frame names neither tag; otherwise what it is and where the tag sits in it.</summary>
    /// <summary>
    /// AngelDust and PixieDust, 8 December: one held the other's rotating-address key and the other had lost its, so the
    /// first addressed the second by an address it could not resolve, and the second could not find the first to answer.
    /// </summary>
    [Fact]
    public async Task Two_phones_out_of_step_on_their_keys_find_each_other_again()
    {
        using var root = new TempRoot();
        await using var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        var inbox = new Inbox();
        using var listening = b.Node.Subscribe(inbox);
        Phone.Meet(a, b);
        await a.Node.SendAsync(b.Address, Encoding.UTF8.GetBytes("first"), Guid.NewGuid());
        Assert.True(await Wait.UntilAsync(() => inbox.Has("first")), "the first message never arrived");
        await Task.Delay(TimeSpan.FromSeconds(6));   // the keys handed over, and the pause between handovers past

        b.NodeServices.GetRequiredService<AetherNet.Mesh.CircleDirectory>().Forget(a.Tag);
        await a.Node.SendAsync(b.Address, Encoding.UTF8.GetBytes("second"), Guid.NewGuid());
        await Task.Delay(TimeSpan.FromSeconds(3));
        await a.Node.SendAsync(b.Address, Encoding.UTF8.GetBytes("third"), Guid.NewGuid());

        Assert.True(await Wait.UntilAsync(() => inbox.Has("third")),
            "once b had lost a's key, a's messages never reached b again");
    }

    private static string? WhoItNames(byte[] frame, string a, string b)
    {
        var text = Encoding.UTF8.GetString(frame);
        if (!text.Contains(a, StringComparison.Ordinal) && !text.Contains(b, StringComparison.Ordinal)) return null;

        try
        {
            var packet = PacketSerializer.Deserialize(frame);
            var where = new List<string>();
            if (packet.SourceUhid == a || packet.SourceUhid == b) where.Add("its source");
            if (packet.DestinationUhid == a || packet.DestinationUhid == b) where.Add("its destination");
            var payload = Encoding.UTF8.GetString(packet.Payload ?? []);
            if (payload.Contains(a, StringComparison.Ordinal) || payload.Contains(b, StringComparison.Ordinal))
                where.Add("its payload");
            return $"{packet.Type}: the tag is in {string.Join(" and ", where)}";
        }
        catch (Exception)
        {
            return $"a {frame.Length}-byte frame that is not a packet holds a tag";
        }
    }
}
