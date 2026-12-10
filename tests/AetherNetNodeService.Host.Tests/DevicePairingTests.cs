// SPDX-License-Identifier: MIT

using AetherNet.Identity;
using AetherNet.Messaging;
using AetherNet.Messaging.Models;
using AetherNet.Security.Services;
using AetherNet.Security.Sync;
using AetherNetNodeService.Host.Devices;
using AetherNetNodeService.Host.Tests.Fakes;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// Pairing one of a person's devices with another (IDENTITY_AND_DATA_SOVEREIGNTY.md §3): the new device shows a card,
/// the one the person already has reads it and the person confirms there, and the two exchange signed links. Two nodes
/// here, with real Ed25519 identities, talking over a wire that stands in for the mesh's sealed messaging.
/// </summary>
public class DevicePairingTests
{
    // ── the card ──────────────────────────────────────────────────────────────

    [Fact]
    public void A_card_reads_back_as_itself()
    {
        var (tag, key) = NewIdentity();
        var card = PairingCard.New(tag, key);

        Assert.True(PairingCard.TryParse(card.Format(), out var read));
        Assert.Equal(card.Tag, read.Tag);
        Assert.Equal(card.PublicKey, read.PublicKey);
        Assert.Equal(card.Secret, read.Secret);
    }

    [Fact]
    public void A_card_carrying_another_devices_key_is_refused()
    {
        var (tag, _) = NewIdentity();
        var (_, otherKey) = NewIdentity();

        Assert.False(PairingCard.TryParse(new PairingCard(tag, otherKey, new byte[16]).Format(), out _));
    }

    [Fact]
    public void An_invite_to_add_a_person_is_not_a_pairing_card()
    {
        var (tag, key) = NewIdentity();

        Assert.False(PairingCard.TryParse(ContactService.BuildInvite(tag.Value, key), out _));
        Assert.False(PairingCard.TryParse(tag.Value, out _));
    }

    [Fact]
    public void Both_devices_work_out_the_same_place_to_meet_and_the_new_one_opens()
    {
        var (tag, key) = NewIdentity();
        var card = PairingCard.New(tag, key);
        Assert.True(PairingCard.TryParse(card.Format(), out var read));

        var shown = card.MeetAt(newDevice: true);
        var reader = read.MeetAt(newDevice: false);

        Assert.Equal(shown.Rendezvous, reader.Rendezvous);
        Assert.True(shown.IStart);
        Assert.False(reader.IStart);
        Assert.Equal(tag.Value, reader.PeerTag);
        Assert.Equal(AetherNet.Rendezvous.Meeting.Length, shown.Rendezvous.Length);
    }

    [Fact]
    public void Another_card_for_the_same_device_meets_somewhere_else()
    {
        var (tag, key) = NewIdentity();

        Assert.NotEqual(
            PairingCard.New(tag, key).MeetAt(newDevice: true).Rendezvous,
            PairingCard.New(tag, key).MeetAt(newDevice: true).Rendezvous);
    }

    [Fact]
    public void A_proof_holds_only_for_its_step_and_exactly_what_it_vouches_for()
    {
        var (tag, key) = NewIdentity();
        var card = PairingCard.New(tag, key);
        var proof = card.Proof("request", "A", "B");

        Assert.True(card.Proves(proof, "request", "A", "B"));
        Assert.False(card.Proves(proof, "request", "A", "C"));
        Assert.False(card.Proves(proof, "answer", "A", "B"));
        Assert.False(PairingCard.New(tag, key).Proves(proof, "request", "A", "B"));
        Assert.False(card.Proves(null, "request", "A", "B"));
    }

    // ── the device list ───────────────────────────────────────────────────────

    [Fact]
    public void The_device_list_is_sealed_on_disk_and_opens_again_with_the_same_key()
    {
        var dir = NewDir();
        var dataKey = SealedFiles.NewKey();
        var list = new OwnDevices(dir, new SealedFiles(dataKey));
        var (tag, key) = NewIdentity();
        list.Put(new OwnDevice(tag.Value, key, "Living room TV", 1, [new Vouch("ME", [1, 2, 3])]));

        var bytes = File.ReadAllBytes(Path.Combine(dir, OwnDevices.FileName));
        Assert.True(SealedFiles.IsSealed(bytes));
        Assert.DoesNotContain("Living room TV", System.Text.Encoding.UTF8.GetString(bytes));
        Assert.False(File.Exists(Path.Combine(dir, OwnDevices.PlainFileName)));

        var again = new OwnDevices(dir, new SealedFiles(dataKey));
        var device = Assert.Single(again.All);
        Assert.Equal("Living room TV", device.Name);
        Assert.Equal(key, device.PublicKey);
        Assert.Equal([1, 2, 3], Assert.Single(device.Links).Link);
    }

    [Fact]
    public void A_device_learned_twice_keeps_every_link_once()
    {
        var list = new OwnDevices(NewDir());
        var (tag, key) = NewIdentity();

        list.Put(new OwnDevice(tag.Value, key, "Tablet", 1, [new Vouch("A", [1])]));
        list.Put(new OwnDevice(tag.Value, key, "", 2, [new Vouch("A", [1]), new Vouch("B", [2])]));

        var device = Assert.Single(list.All);
        Assert.Equal("Tablet", device.Name);
        Assert.Equal(["A", "B"], device.Links.Select(l => l.By));
    }

    [Fact]
    public void Forgetting_a_device_drops_its_word_for_this_one_too()
    {
        var list = new OwnDevices(NewDir());
        var (tag, key) = NewIdentity();
        list.Put(new OwnDevice(tag.Value, key, "Laptop", 1, []));
        list.VouchedForMe(new Vouch(tag.Value, [9]));

        Assert.True(list.Remove(tag.Value));
        Assert.Empty(list.All);
        Assert.Empty(list.VouchingForMe);
        Assert.False(list.Remove(tag.Value));
    }

    // ── pairing ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_device_that_reads_the_card_and_the_one_that_showed_it_each_keep_the_other_with_a_signed_link()
    {
        using var tv = await Node.NewAsync("Living room TV");
        using var phone = await Node.NewAsync("Pixel 7a");
        Node.Wire(phone, tv);

        var card = await tv.Pairing.ShowCardAsync();
        var paired = await phone.Pairing.PairAsync(card);

        Assert.Equal(tv.Tag, paired.Tag);
        Assert.Equal("Living room TV", paired.Name);

        // The phone keeps the TV, vouched for by the phone itself; the TV keeps the phone, vouched for by the TV.
        var tvOnPhone = Assert.Single(phone.Devices.All);
        Assert.True(Vouches(Assert.Single(tvOnPhone.Links), phone, tv));
        var phoneOnTv = Assert.Single(tv.Devices.All);
        Assert.Equal("Pixel 7a", phoneOnTv.Name);
        Assert.True(Vouches(Assert.Single(phoneOnTv.Links), tv, phone));

        // And each keeps the other's word for itself.
        Assert.True(Vouches(Assert.Single(tv.Devices.VouchingForMe), phone, tv));
        Assert.True(Vouches(Assert.Single(phone.Devices.VouchingForMe), tv, phone));
    }

    [Fact]
    public async Task The_new_device_gets_the_persons_contacts()
    {
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");
        Node.Wire(phone, tv);
        var (friend, friendKey) = NewIdentity();
        phone.Contacts.Have.Add(new PairedContact(friend.Value, friendKey, "Thandi"));

        await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());

        var contact = Assert.Single(tv.Contacts.Imported);
        Assert.Equal(friend.Value, contact.Tag);
        Assert.Equal(friendKey, contact.PublicKey);
        Assert.Equal("Thandi", contact.Name);
        Assert.Equal("Phone", tv.Contacts.From);
    }

    [Fact]
    public async Task The_new_device_learns_the_persons_other_devices_with_the_links_that_vouch_for_them()
    {
        using var tablet = await Node.NewAsync("Tablet");
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");

        Node.Wire(phone, tablet);
        await phone.Pairing.PairAsync(await tablet.Pairing.ShowCardAsync());

        Node.Wire(phone, tv);
        await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());

        var tabletOnTv = Assert.Single(tv.Devices.All, d => d.Tag == tablet.Tag);
        Assert.Equal("Tablet", tabletOnTv.Name);
        Assert.True(Vouches(Assert.Single(tabletOnTv.Links), phone, tablet));
        Assert.Contains(tv.Devices.All, d => d.Tag == phone.Tag);
    }

    [Fact]
    public async Task Nothing_is_sent_until_the_person_confirms_on_the_device_that_read_the_card()
    {
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone", confirmed: false);
        Node.Wire(phone, tv);

        var refused = await Assert.ThrowsAsync<PairingException>(async () => await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync()));

        Assert.Equal(AetherNetNodeService.NodeLockWords.ConfirmFirst, refused.Message);
        Assert.Empty(phone.Messaging.Sent);
        Assert.Empty(tv.Devices.All);
    }

    /// <summary>
    /// Both ends confirm, each on its own device: a device left unlocked, or picked up, does not show a code that would
    /// pair it with someone else's phone (the owner's word, 2026-12-04: "that way stealth pairing can be avoided").
    /// </summary>
    [Fact]
    public async Task A_device_shows_its_code_only_once_the_person_confirms_on_it()
    {
        using var tv = await Node.NewAsync("TV", confirmed: false);

        var refused = await Assert.ThrowsAsync<PairingException>(() => tv.Pairing.ShowCardAsync());

        Assert.Equal(AetherNetNodeService.NodeLockWords.ConfirmFirst, refused.Message);
        Assert.Equal([AetherNetNodeService.NodeLockWords.PairThisDevice], tv.Asked);
    }

    [Fact]
    public async Task Each_end_of_a_pairing_is_confirmed_for_its_own_part()
    {
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");
        Node.Wire(phone, tv);

        await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());

        Assert.Equal([AetherNetNodeService.NodeLockWords.PairThisDevice], tv.Asked);
        Assert.Equal([AetherNetNodeService.NodeLockWords.AddDevice], phone.Asked);
        Assert.Contains(tv.Devices.All, d => d.Tag == phone.Tag);
    }

    [Fact]
    public async Task A_device_that_did_not_read_this_card_is_turned_away()
    {
        using var tv = await Node.NewAsync("TV");
        using var stranger = await Node.NewAsync("Stranger", answerWithin: TimeSpan.FromSeconds(1));
        Node.Wire(stranger, tv);

        // The TV's tag and key, which anyone near it could learn, but not the secret its card carries.
        Assert.True(PairingCard.TryParse(await tv.Pairing.ShowCardAsync(), out var card));
        var guessed = new PairingCard(card.Tag, card.PublicKey, new byte[PairingCard.SecretLength]).Format();

        var refused = await Assert.ThrowsAsync<PairingException>(() => stranger.Pairing.PairAsync(guessed));

        Assert.Contains("did not answer", refused.Message);
        Assert.Empty(tv.Devices.All);
        Assert.Empty(stranger.Devices.All);
    }

    [Fact]
    public async Task A_card_pairs_once()
    {
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");
        using var other = await Node.NewAsync("Other", answerWithin: TimeSpan.FromSeconds(1));
        var card = await tv.Pairing.ShowCardAsync();

        Node.Wire(phone, tv);
        await phone.Pairing.PairAsync(card);

        Node.Wire(other, tv);
        await Assert.ThrowsAsync<PairingException>(() => other.Pairing.PairAsync(card));

        Assert.Equal([phone.Tag], tv.Devices.All.Select(d => d.Tag));
    }

    [Fact]
    public async Task A_card_left_too_long_no_longer_pairs()
    {
        var clock = new Clock(DateTimeOffset.UnixEpoch.AddDays(20_000));
        using var tv = await Node.NewAsync("TV", time: clock);
        using var phone = await Node.NewAsync("Phone", answerWithin: TimeSpan.FromSeconds(1));
        Node.Wire(phone, tv);

        var card = await tv.Pairing.ShowCardAsync();
        clock.Now += DevicePairing.CardLasts + TimeSpan.FromSeconds(1);

        await Assert.ThrowsAsync<PairingException>(() => phone.Pairing.PairAsync(card));
        Assert.Empty(tv.Devices.All);
    }

    [Fact]
    public async Task A_pairing_waits_for_the_mesh_to_be_able_to_send()
    {
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");
        Node.Wire(phone, tv);
        phone.Messaging.RefuseFirst = 2;   // no session yet: the mesh keeps it and says so

        var paired = await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());

        Assert.Equal(tv.Tag, paired.Tag);
        var requests = phone.Messaging.SentOfKind("pair");
        Assert.True(requests.Count >= 3);
        Assert.Single(requests.Select(m => m.Id).Distinct());   // the same message each time: it goes once
    }

    [Fact]
    public void A_pairing_message_says_what_it_is_in_its_own_bytes()
    {
        Assert.True(DevicePairing.IsPairing("AETHERDEVICE\n{\"kind\":\"pair\"}"u8));
        Assert.False(DevicePairing.IsPairing("\u0001hello"u8));     // a chat message's first byte is its kind
        Assert.False(DevicePairing.IsPairing("XQ7F3KADD{}"u8));     // the add-back handshake is not pairing
        Assert.False(DevicePairing.IsPairing([]));
    }

    [Fact]
    public async Task Every_pairing_message_sent_says_it_is_one()
    {
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");
        Node.Wire(phone, tv);

        await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());

        Assert.NotEmpty(phone.Messaging.Payloads);
        Assert.NotEmpty(tv.Messaging.Payloads);
        Assert.All(phone.Messaging.Payloads.Concat(tv.Messaging.Payloads), p => Assert.True(DevicePairing.IsPairing(p)));
    }

    /// <summary>
    /// A message can land on a device it was not meant for, and a session can be set up by a device answering for a tag
    /// that is not its own (found 2026-12-04). The proofs stop such a device pairing; sealed, it reads nothing either —
    /// not the person's contacts, not their devices, not the links.
    /// </summary>
    [Fact]
    public async Task What_a_pairing_carries_is_sealed_under_the_code()
    {
        using var tablet = await Node.NewAsync("Tablet");
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");
        Node.Wire(phone, tablet);
        await phone.Pairing.PairAsync(await tablet.Pairing.ShowCardAsync());
        var (friend, friendKey) = NewIdentity();
        phone.Contacts.Have.Add(new PairedContact(friend.Value, friendKey, "Thandi"));
        Node.Wire(phone, tv);
        phone.Messaging.ClearSent();
        tv.Messaging.ClearSent();

        await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());

        // The request and the answer, as they went over the wire.
        var onTheWire = phone.Messaging.Payloads.Concat(tv.Messaging.Payloads)
            .Where(p => p.AsSpan().IndexOf("\"pair"u8) >= 0)
            .Select(p => System.Text.Encoding.UTF8.GetString(p))
            .ToList();
        Assert.Equal(2, onTheWire.Count);
        foreach (var text in onTheWire)
        {
            Assert.Contains("\"sealed\"", text);
            Assert.DoesNotContain("Thandi", text);
            Assert.DoesNotContain(friend.Value, text);
            Assert.DoesNotContain(tablet.Tag, text);
            Assert.DoesNotContain("\"contacts\"", text);
            Assert.DoesNotContain("\"link\"", text);
        }

        // And it still paired, contacts and devices carried across inside the seal.
        Assert.Contains(tv.Contacts.Imported, c => c.Name == "Thandi");
        Assert.True(tv.Devices.Contains(tablet.Tag));
    }

    /// <summary>
    /// Device to device (the owner's word, 2026-12-04): both meet at the card's place — the new device opening it for as
    /// long as its card lasts, the other going there for as long as it waits — and both let it go once it is done.
    /// </summary>
    [Fact]
    public async Task Both_devices_meet_at_the_cards_place_and_let_it_go_once_they_have_paired()
    {
        var onTv = new RecordingMeetings();
        var onPhone = new RecordingMeetings();
        using var tv = await Node.NewAsync("TV", meetings: onTv);
        using var phone = await Node.NewAsync("Phone", meetings: onPhone, answerWithin: TimeSpan.FromSeconds(30));
        Node.Wire(phone, tv);

        await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());
        await Until(() => !onTv.Ended.IsEmpty);

        var (opened, openFor) = Assert.Single(onTv.Met);
        Assert.True(opened.IStart);
        Assert.Equal(DevicePairing.CardLasts, openFor);
        var (went, goFor) = Assert.Single(onPhone.Met);
        Assert.False(went.IStart);
        Assert.Equal(TimeSpan.FromSeconds(30), goFor);
        Assert.Equal(opened.Rendezvous, went.Rendezvous);

        Assert.Equal(opened.Rendezvous, Assert.Single(onTv.Ended).Rendezvous);
        Assert.Equal(went.Rendezvous, Assert.Single(onPhone.Ended).Rendezvous);
    }

    [Fact]
    public async Task A_card_replaced_or_put_away_lets_its_meeting_go()
    {
        var onTv = new RecordingMeetings();
        using var tv = await Node.NewAsync("TV", meetings: onTv);

        await tv.Pairing.ShowCardAsync();
        await tv.Pairing.ShowCardAsync();
        tv.Pairing.StopShowing();

        var met = onTv.Met.Select(m => m.Meeting.Rendezvous).ToList();
        Assert.Equal(2, met.Count);
        Assert.Equal(met, onTv.Ended.Select(m => m.Rendezvous));
    }

    /// <summary>Where a pairing asked the radios to meet, and which meetings it let go.</summary>
    private sealed class RecordingMeetings : IOneOffMeetings
    {
        public System.Collections.Concurrent.ConcurrentQueue<(AetherNet.Rendezvous.Meeting Meeting, TimeSpan For)> Met { get; } = new();

        public System.Collections.Concurrent.ConcurrentQueue<AetherNet.Rendezvous.Meeting> Ended { get; } = new();

        public void Meet(AetherNet.Rendezvous.Meeting meeting, TimeSpan forHowLong) => Met.Enqueue((meeting, forHowLong));

        public void End(AetherNet.Rendezvous.Meeting meeting) => Ended.Enqueue(meeting);
    }

    [Fact]
    public void A_card_opens_only_what_it_sealed_for_that_step()
    {
        var (tag, key) = NewIdentity();
        var card = PairingCard.New(tag, key);
        var other = PairingCard.New(tag, key);
        var sealedBytes = card.Seal("request", "hello"u8);

        Assert.Equal("hello"u8.ToArray(), card.Open("request", sealedBytes));
        Assert.Null(card.Open("answer", sealedBytes));                 // a request is not an answer
        Assert.Null(other.Open("request", sealedBytes));               // another card's secret opens nothing
        sealedBytes[^1] ^= 1;
        Assert.Null(card.Open("request", sealedBytes));                // altered on the way
    }

    [Fact]
    public async Task A_devices_own_card_does_not_pair_it_with_itself()
    {
        using var phone = await Node.NewAsync("Phone");
        var mine = await phone.Pairing.ShowCardAsync();

        await Assert.ThrowsAsync<PairingException>(() => phone.Pairing.PairAsync(mine));
        Assert.Empty(phone.Messaging.Sent);
    }

    // ── the person's other devices hearing of it ─────────────────────────────

    [Fact]
    public async Task A_device_paired_later_reaches_the_ones_paired_before()
    {
        using var tablet = await Node.NewAsync("Tablet");
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");
        Node.Wire(phone, tablet);
        await phone.Pairing.PairAsync(await tablet.Pairing.ShowCardAsync());
        Node.Wire(phone, tv);
        Node.Wire(tablet, tv);

        await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());

        await Until(() => tablet.Devices.Contains(tv.Tag));
        var tvOnTablet = tablet.Devices.Find(tv.Tag)!;
        Assert.Equal("TV", tvOnTablet.Name);
        Assert.True(Vouches(Assert.Single(tvOnTablet.Links), phone, tv));
    }

    /// <summary>
    /// AngelDust and PixieDust paired; the Redmi12, on its own, reads AngelDust's code (2026-12-04). Before, only the
    /// device that read a code told the person's others, so PixieDust never heard of the Redmi12, nor the Redmi12 of it.
    /// </summary>
    [Fact]
    public async Task A_device_that_reads_the_code_of_one_already_paired_reaches_all_of_the_persons_devices()
    {
        using var angel = await Node.NewAsync("AngelDust");
        using var pixie = await Node.NewAsync("PixieDust");
        using var redmi = await Node.NewAsync("Redmi12");
        Node.Wire(pixie, angel);
        await pixie.Pairing.PairAsync(await angel.Pairing.ShowCardAsync());
        Node.Wire(redmi, angel);
        Node.Wire(redmi, pixie);

        await redmi.Pairing.PairAsync(await angel.Pairing.ShowCardAsync());

        // The Redmi12 learns PixieDust from AngelDust's answer, on AngelDust's word for it...
        var pixieOnRedmi = Assert.Single(redmi.Devices.All, d => d.Tag == pixie.Tag);
        Assert.Contains(pixieOnRedmi.Links, l => Vouches(l, angel, pixie));

        // ...and PixieDust learns the Redmi12 from AngelDust, on AngelDust's word.
        await Until(() => pixie.Devices.Contains(redmi.Tag));
        Assert.Contains(pixie.Devices.Find(redmi.Tag)!.Links, l => Vouches(l, angel, redmi));
        Assert.True(angel.Devices.Contains(redmi.Tag));
        Assert.True(angel.Devices.Contains(pixie.Tag));
    }

    [Fact]
    public async Task Two_sets_of_the_persons_devices_become_one_in_a_single_pairing()
    {
        using var phone = await Node.NewAsync("Phone");
        using var tv = await Node.NewAsync("TV");
        using var laptop = await Node.NewAsync("Laptop");
        using var tablet = await Node.NewAsync("Tablet");
        Node.Wire(phone, tv);
        Node.Wire(laptop, tablet);
        await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());
        await laptop.Pairing.PairAsync(await tablet.Pairing.ShowCardAsync());
        Node.Wire(laptop, tv);
        Node.Wire(laptop, phone);
        Node.Wire(tablet, tv);
        Node.Wire(tablet, phone);

        // The laptop reads the TV's code: one pairing, between one device of each set.
        await laptop.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());

        Node[] all = [phone, tv, laptop, tablet];
        foreach (var device in all)
            await Until(() => all.Where(o => o != device).All(o => device.Devices.Contains(o.Tag)));

        // Each learned the far set on the word of a device it already had.
        Assert.Contains(phone.Devices.Find(tablet.Tag)!.Links, l => Vouches(l, tv, tablet));
        Assert.Contains(tablet.Devices.Find(phone.Tag)!.Links, l => Vouches(l, laptop, phone));
    }

    [Fact]
    public async Task Forgetting_a_device_cuts_it_off_on_the_persons_other_devices_too()
    {
        using var tablet = await Node.NewAsync("Tablet");
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");
        Node.Wire(phone, tablet);
        Node.Wire(phone, tv);
        Node.Wire(tablet, tv);
        await phone.Pairing.PairAsync(await tablet.Pairing.ShowCardAsync());
        await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());
        await Until(() => tablet.Devices.Contains(tv.Tag));

        Assert.True(await phone.Pairing.ForgetAsync(tv.Tag));

        Assert.False(phone.Devices.Contains(tv.Tag));
        await Until(() => !tablet.Devices.Contains(tv.Tag));
        Assert.True(tablet.Devices.IsRevoked(tv.Tag));

        // And the TV, told it was cut off, lets go of every one of the person's devices.
        await Until(() => tv.Devices.All.Count == 0);
        Assert.Empty(tv.Devices.VouchingForMe);
        Assert.False(await phone.Pairing.ForgetAsync(tv.Tag));   // already gone
    }

    [Fact]
    public async Task A_device_that_is_not_one_of_the_persons_cannot_cut_one_off()
    {
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");
        using var stranger = await Node.NewAsync("Stranger");
        Node.Wire(phone, tv);
        await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());

        // The stranger lists the person's phone and TV as if they were its own, and cuts the phone off: a signed
        // revocation, sent to the TV — signed by a device that is not one of the person's.
        Node.Wire(stranger, tv);
        Node.Wire(stranger, phone);
        stranger.Devices.Put(new OwnDevice(phone.Tag, phone.Key, "Phone", 0, []));
        stranger.Devices.Put(new OwnDevice(tv.Tag, tv.Key, "TV", 0, []));
        Assert.True(await stranger.Pairing.ForgetAsync(phone.Tag));
        await Until(() => stranger.Messaging.Payloads.Count >= 2);
        await Task.Delay(300);

        Assert.True(tv.Devices.Contains(phone.Tag));
        Assert.False(tv.Devices.IsRevoked(phone.Tag));
        Assert.True(phone.Devices.Contains(tv.Tag));
    }

    [Fact]
    public async Task A_device_cut_off_is_not_learned_again_from_another_devices_list_but_pairing_it_takes_it_back()
    {
        using var tablet = await Node.NewAsync("Tablet");
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");
        Node.Wire(phone, tablet);
        Node.Wire(phone, tv);
        Node.Wire(tablet, tv);
        await phone.Pairing.PairAsync(await tablet.Pairing.ShowCardAsync());
        await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());
        await Until(() => tablet.Devices.Contains(tv.Tag));

        await tablet.Pairing.ForgetAsync(tv.Tag);
        await Until(() => phone.Devices.IsRevoked(tv.Tag));

        // Another device's list naming the TV does not bring it back...
        phone.Devices.Put(new OwnDevice(tv.Tag, tv.Key, "TV", 0, []));
        Assert.False(phone.Devices.Contains(tv.Tag));

        // ...the person pairing it again does.
        await phone.Pairing.PairAsync(await tv.Pairing.ShowCardAsync());
        Assert.True(phone.Devices.Contains(tv.Tag));
        Assert.False(phone.Devices.IsRevoked(tv.Tag));
    }

    // ── a device that was away, hearing of it the next time it meets one ─────

    /// <summary>
    /// 5 December: PixieDust's AetherNet was locked when the Redmi12 read AngelDust's code. AngelDust told PixieDust once;
    /// the mesh handed that to the phone on the link — the Redmi12 — and called it sent, and nothing told PixieDust again.
    /// PixieDust unlocked, met both, and never learned the Redmi12.
    /// </summary>
    [Fact]
    public async Task A_device_locked_while_another_was_paired_learns_it_when_it_next_meets_one_of_the_persons_devices()
    {
        using var angel = await Node.NewAsync("AngelDust");
        using var pixie = await Node.NewAsync("PixieDust");
        using var redmi = await Node.NewAsync("Redmi12");
        await Node.PairAsync(reader: pixie, shower: angel);
        await PixieDustIsLockedWhileTheRedmi12ReadsAngelDustsCode(angel, pixie, redmi);

        // PixieDust unlocks, and its radios link with AngelDust.
        Node.Meet(pixie, angel);

        await Until(() => pixie.Devices.Contains(redmi.Tag));
        Assert.Contains(pixie.Devices.Find(redmi.Tag)!.Links, l => Vouches(l, angel, redmi));
    }

    [Fact]
    public async Task A_device_that_comes_back_learns_the_new_one_from_the_new_one_itself_on_the_word_of_a_device_it_knows()
    {
        using var angel = await Node.NewAsync("AngelDust");
        using var pixie = await Node.NewAsync("PixieDust");
        using var redmi = await Node.NewAsync("Redmi12");
        await Node.PairAsync(reader: pixie, shower: angel);
        await PixieDustIsLockedWhileTheRedmi12ReadsAngelDustsCode(angel, pixie, redmi);

        // Only the Redmi12 is near when PixieDust comes back: it introduces itself, on AngelDust's signed word for it.
        Node.Meet(pixie, redmi);

        await Until(() => pixie.Devices.Contains(redmi.Tag));
        Assert.Contains(pixie.Devices.Find(redmi.Tag)!.Links, l => Vouches(l, angel, redmi));
    }

    [Fact]
    public async Task A_device_that_no_device_of_the_persons_vouches_for_cannot_introduce_itself()
    {
        using var phone = await Node.NewAsync("Phone");
        using var tv = await Node.NewAsync("TV");
        using var stranger = await Node.NewAsync("Stranger");
        await Node.PairAsync(reader: phone, shower: tv);

        // The stranger knows the TV's tag and key — both public — and lists it as one of its own, then meets it.
        stranger.Devices.Put(new OwnDevice(tv.Tag, tv.Key, "TV", 0, []));
        Node.Meet(stranger, tv);
        await Until(() => stranger.Messaging.SentOfKind("devices").Count >= 1);
        await Task.Delay(300);

        Assert.False(tv.Devices.Contains(stranger.Tag));
        Assert.Equal(new[] { phone.Tag }, tv.Devices.All.Select(d => d.Tag));
    }

    [Fact]
    public async Task A_device_away_when_one_was_cut_off_forgets_it_when_it_next_meets_the_persons_devices()
    {
        using var tablet = await Node.NewAsync("Tablet");
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");
        await Node.PairAsync(reader: phone, shower: tablet);
        await Node.PairAsync(reader: phone, shower: tv);
        Node.Wire(tablet, tv);
        await Until(() => tablet.Devices.Contains(tv.Tag));

        // The tablet is away when the phone cuts the TV off; the phone's word to it goes nowhere.
        Node.Unwire(tablet, phone);
        Node.Unwire(tablet, tv);
        phone.Messaging.LoseWhenAbsent = true;
        Assert.True(await phone.Pairing.ForgetAsync(tv.Tag));
        await Task.Delay(300);
        Assert.True(tablet.Devices.Contains(tv.Tag));

        Node.Meet(tablet, phone);

        await Until(() => tablet.Devices.IsRevoked(tv.Tag));
        Assert.False(tablet.Devices.Contains(tv.Tag));
    }

    /// <summary>
    /// Catching up spreads what a device knows, so it must spread what was cut off too: a device that missed a cut-off
    /// must not hand the device cut off to one of the person's that never had it.
    /// </summary>
    [Fact]
    public async Task A_device_cut_off_is_not_spread_by_one_that_missed_it()
    {
        using var tablet = await Node.NewAsync("Tablet");
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");
        using var laptop = await Node.NewAsync("Laptop");
        await Node.PairAsync(reader: phone, shower: tablet);
        await Node.PairAsync(reader: phone, shower: tv);
        Node.Wire(tablet, tv);
        await Until(() => tablet.Devices.Contains(tv.Tag));

        // The tablet is away while the phone cuts the TV off and then pairs the laptop.
        Node.Unwire(tablet, phone);
        Node.Unwire(tablet, tv);
        phone.Messaging.LoseWhenAbsent = true;
        await phone.Pairing.ForgetAsync(tv.Tag);
        await Node.PairAsync(reader: phone, shower: laptop);
        await Until(() => laptop.Devices.IsRevoked(tv.Tag));

        // The laptop meets the tablet, which still lists the TV.
        Node.Meet(laptop, tablet);

        await Until(() => tablet.Devices.IsRevoked(tv.Tag));
        await Task.Delay(300);
        Assert.False(laptop.Devices.Contains(tv.Tag));
        Assert.True(tablet.Devices.Contains(laptop.Tag));
    }

    [Fact]
    public async Task A_device_paired_again_is_not_cut_off_again_by_an_older_cut_off()
    {
        using var tablet = await Node.NewAsync("Tablet");
        using var tv = await Node.NewAsync("TV");
        using var phone = await Node.NewAsync("Phone");
        using var laptop = await Node.NewAsync("Laptop");
        await Node.PairAsync(reader: phone, shower: tablet);
        await Node.PairAsync(reader: phone, shower: tv);
        await Node.PairAsync(reader: phone, shower: laptop);
        Node.Wire(tablet, tv);
        await Until(() => tablet.Devices.Contains(tv.Tag) && laptop.Devices.Contains(tv.Tag));

        // The laptop is away when the tablet cuts the TV off; it hears of it later, from the tablet.
        Node.Unwire(laptop, phone);
        tablet.Messaging.LoseWhenAbsent = true;
        await tablet.Pairing.ForgetAsync(tv.Tag);
        await Until(() => phone.Devices.IsRevoked(tv.Tag));
        Node.Meet(laptop, tablet);
        await Until(() => laptop.Devices.IsRevoked(tv.Tag));
        Node.Unwire(laptop, tablet);

        // The person pairs the TV with the phone again. Then the laptop, still holding the old cut-off, meets the phone.
        await Task.Delay(5);
        await Node.PairAsync(reader: phone, shower: tv);
        var heard = phone.Messaging.SentOfKind("have", to: laptop.Tag).Count;
        Node.Meet(laptop, phone);
        await Until(() => phone.Messaging.SentOfKind("have", to: laptop.Tag).Count > heard);
        await Task.Delay(300);

        Assert.True(phone.Devices.Contains(tv.Tag));
        Assert.False(phone.Devices.IsRevoked(tv.Tag));
        Assert.NotEmpty(tv.Devices.All);   // and the TV was not told it is cut off
    }

    /// <summary>The mesh says a message went when a radio took it, to whichever phone it was linked with.</summary>
    [Fact]
    public async Task A_device_is_told_again_until_it_says_it_has_the_list()
    {
        using var angel = await Node.NewAsync("AngelDust", askAgainAfter: TimeSpan.FromMilliseconds(200));
        using var pixie = await Node.NewAsync("PixieDust");
        using var redmi = await Node.NewAsync("Redmi12");
        await Node.PairAsync(reader: pixie, shower: angel);
        await PixieDustIsLockedWhileTheRedmi12ReadsAngelDustsCode(angel, pixie, redmi);

        angel.Messaging.LoseNextTo[pixie.Tag] = 2;   // the next two go to another phone, "sent"
        Node.Meet(pixie, angel);

        await Until(() => pixie.Devices.Contains(redmi.Tag));
        Assert.True(angel.Messaging.SentOfKind("devices", to: pixie.Tag).Count >= 3);
    }

    /// <summary>
    /// A radio can announce the same link over and over (AngelDust's Bluetooth, 5 December: five a second). Each announcement
    /// wakes a telling that is waiting; at most one in <see cref="DevicePairing.NudgeEvery"/> may.
    /// </summary>
    [Fact]
    public async Task A_device_announced_over_and_over_while_it_is_being_told_is_not_told_over_and_over()
    {
        using var angel = await Node.NewAsync("AngelDust", askAgainAfter: TimeSpan.FromSeconds(10));
        using var pixie = await Node.NewAsync("PixieDust");
        using var redmi = await Node.NewAsync("Redmi12");
        await Node.PairAsync(reader: pixie, shower: angel);
        await PixieDustIsLockedWhileTheRedmi12ReadsAngelDustsCode(angel, pixie, redmi);

        // AngelDust's radio says it linked with PixieDust, which is still away: the telling waits for an answer.
        angel.Radio.PeerLabel = pixie.Tag;
        angel.Radio.Link();
        await Until(() => angel.Messaging.SentOfKind("devices", to: pixie.Tag).Count >= 1);
        await Task.Delay(300);
        var before = angel.Messaging.SentOfKind("devices", to: pixie.Tag).Count;

        for (var i = 0; i < 20; i++) angel.Radio.Link();
        await Task.Delay(500);

        Assert.True(angel.Messaging.SentOfKind("devices", to: pixie.Tag).Count <= before + 1);
    }

    [Fact]
    public async Task A_device_that_has_the_list_is_not_told_it_again_however_often_it_is_seen()
    {
        using var angel = await Node.NewAsync("AngelDust");
        using var pixie = await Node.NewAsync("PixieDust");
        await Node.PairAsync(reader: pixie, shower: angel);
        Node.Meet(pixie, angel);
        await Until(() => angel.Messaging.SentOfKind("have", to: pixie.Tag).Count >= 1
            && pixie.Messaging.SentOfKind("have", to: angel.Tag).Count >= 1);
        await Task.Delay(300);
        var told = angel.Messaging.SentOfKind("devices", to: pixie.Tag).Count;

        for (var i = 0; i < 5; i++) Node.Meet(pixie, angel);
        await Task.Delay(300);

        Assert.Equal(told, angel.Messaging.SentOfKind("devices", to: pixie.Tag).Count);
    }

    /// <summary>
    /// AngelDust and PixieDust are paired. PixieDust's AetherNet is locked — it is off the mesh, and a message for it is
    /// "sent" to nobody — while the Redmi12 reads AngelDust's code; afterwards PixieDust does not know the Redmi12.
    /// </summary>
    private static async Task PixieDustIsLockedWhileTheRedmi12ReadsAngelDustsCode(Node angel, Node pixie, Node redmi)
    {
        Node.Unwire(pixie, angel);
        angel.Messaging.LoseWhenAbsent = true;
        await Node.PairAsync(reader: redmi, shower: angel);
        await Task.Delay(300);
        Assert.False(pixie.Devices.Contains(redmi.Tag));
        Assert.True(redmi.Devices.Contains(pixie.Tag));
    }

    [Fact]
    public void Only_a_revocations_own_bytes_count_as_one()
    {
        var (tag, key) = NewIdentity();

        Assert.True(DevicePairing.IsRevocationBody(DeviceRevocationCodec.SignedBody(tag.Value, key, 1, "lost")));
        Assert.False(DevicePairing.IsRevocationBody(DeviceLinkCodec.SignedBody(tag.Value, key, 1)));
        Assert.False(DevicePairing.IsLinkBody(DeviceRevocationCodec.SignedBody(tag.Value, key, 1, "lost")));
        Assert.True(DevicePairing.IsLinkBody(DeviceLinkCodec.SignedBody(tag.Value, key, 1)));
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    /// <summary>Wait until something the other devices do in the background has happened, or fail after five seconds.</summary>
    private static async Task Until(Func<bool> done)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!done())
        {
            if (DateTime.UtcNow > until) Assert.Fail("It did not happen within five seconds.");
            await Task.Delay(20);
        }
    }

    private static (AetherNetTag Tag, byte[] Key) NewIdentity()
    {
        var (_, publicKey) = Ed25519SigningService.GenerateKeyPair();
        return (AetherNetTag.FromPublicKey(publicKey), publicKey);
    }

    private static string NewDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aether-devices-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Whether a vouch is <paramref name="by"/>'s signed word for <paramref name="forDevice"/>.</summary>
    private static bool Vouches(Vouch vouch, Node by, Node forDevice)
    {
        var link = DeviceLinkCodec.Deserialize(vouch.Link);
        return vouch.By == by.Tag && link.DeviceId == forDevice.Tag
            && link.DevicePublicKey.AsSpan().SequenceEqual(forDevice.Key)
            && DeviceLinkCodec.Verify(link, by.Key);
    }

    private sealed class Node : IDisposable
    {
        public required string Tag { get; init; }
        public required byte[] Key { get; init; }
        public required FakeMessaging Messaging { get; init; }
        public required FakeRadioMesh Radio { get; init; }
        public required OwnDevices Devices { get; init; }
        public required FakeContacts Contacts { get; init; }
        public required DevicePairing Pairing { get; init; }

        /// <summary>What this node asked the person to confirm, in order.</summary>
        public required List<string> Asked { get; init; }

        public static async Task<Node> NewAsync(string name, bool confirmed = true, TimeSpan? answerWithin = null, TimeProvider? time = null,
            IOneOffMeetings? meetings = null, TimeSpan? askAgainAfter = null)
        {
            var identity = new NodeIdentity(new MemoryIdentityStore());
            var tag = (await identity.GetOrMintAsync()).Value;
            var messaging = new FakeMessaging(tag);
            var radio = new FakeRadioMesh(tag);

            // In memory, as the identity is: a handshake between nodes in this process must not wait on the disk. On the
            // dev PC a half-minute disk stall held these writes past the twenty seconds the nodes wait for an answer,
            // and a pairing that was never wrong failed (2026-12-10). The tests of the list on disk keep their files.
            var devices = OwnDevices.InMemory();
            var contacts = new FakeContacts();
            var asked = new List<string>();
            var pairing = new DevicePairing(identity, messaging, radio, devices, contacts,
                purpose =>
                {
                    lock (asked) asked.Add(purpose);
                    return confirmed;
                },
                name, time: time, answerWithin: answerWithin ?? TimeSpan.FromSeconds(20), meetings: meetings,
                askAgainAfter: askAgainAfter);
            return new Node
            {
                Tag = tag,
                Key = await identity.GetPublicKeyAsync(),
                Messaging = messaging,
                Radio = radio,
                Devices = devices,
                Contacts = contacts,
                Pairing = pairing,
                Asked = asked,
            };
        }

        /// <summary>Connect two nodes, each to the other, beside whatever each is connected to already.</summary>
        public static void Wire(Node a, Node b)
        {
            a.Messaging.Peers[b.Tag] = b.Messaging;
            b.Messaging.Peers[a.Tag] = a.Messaging;
        }

        /// <summary>Take two nodes apart: neither reaches the other.</summary>
        public static void Unwire(Node a, Node b)
        {
            a.Messaging.Peers.TryRemove(b.Tag, out _);
            b.Messaging.Peers.TryRemove(a.Tag, out _);
        }

        /// <summary>Two nodes meet: connected, and each one's radio says it linked with the other.</summary>
        public static void Meet(Node a, Node b)
        {
            Wire(a, b);
            a.Radio.PeerLabel = b.Tag;
            a.Radio.Link();
            b.Radio.PeerLabel = a.Tag;
            b.Radio.Link();
        }

        /// <summary>Pair two nodes, connecting them first: <paramref name="reader"/> reads <paramref name="shower"/>'s code.</summary>
        public static async Task PairAsync(Node reader, Node shower)
        {
            Wire(reader, shower);
            await reader.Pairing.PairAsync(await shower.Pairing.ShowCardAsync());
        }

        public void Dispose() => Pairing.Dispose();
    }

    private sealed class MemoryIdentityStore : INodeIdentityStore
    {
        private byte[]? _key;
        public bool Exists => _key is not null;
        public byte[]? Load() => _key;
        public void Save(byte[] privateKey) => _key = privateKey;
    }

    private sealed class FakeContacts : IPairedContacts
    {
        public List<PairedContact> Have { get; } = [];
        public List<PairedContact> Imported { get; } = [];
        public string? From { get; private set; }

        public IReadOnlyList<PairedContact> Export() => Have.ToList();

        public Task ImportAsync(IReadOnlyList<PairedContact> contacts, string fromDevice)
        {
            Imported.AddRange(contacts);
            From = fromDevice;
            return Task.CompletedTask;
        }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// The mesh's sealed messaging, between two nodes: what one sends arrives at the other, from its sender, as the
    /// plaintext the mesh opened — and, as on the mesh, without the type it was sent as: what arrives says "text". It can
    /// refuse the first few sends, as the mesh does until it has a session.
    /// </summary>
    private sealed class FakeMessaging(string me) : IMessagingService
    {
        public System.Collections.Concurrent.ConcurrentDictionary<string, FakeMessaging> Peers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int RefuseFirst { get; set; }
        public List<MeshMessage> Sent { get; } = [];

        /// <summary>
        /// As the real mesh does: a send to a device that is not there is still "sent" — a radio took it, to whichever
        /// phone it was linked with, or none — and it never arrives.
        /// </summary>
        public bool LoseWhenAbsent { get; set; }

        /// <summary>How many of the next sends to each device go to another phone, "sent", and never arrive.</summary>
        public System.Collections.Concurrent.ConcurrentDictionary<string, int> LoseNextTo { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The pairing messages of one kind sent, optionally to one device only.</summary>
        public List<MeshMessage> SentOfKind(string kind, string? to = null)
        {
            var marker = System.Text.Encoding.UTF8.GetBytes($"\"kind\":\"{kind}\"");
            lock (Sent)
            {
                return Sent.Where((m, i) => _payloads[i].AsSpan().IndexOf(marker) >= 0
                        && (to is null || string.Equals(m.RecipientUhid, to, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }
        }

        public event EventHandler<MeshMessage>? MessageReceived;
#pragma warning disable CS0067 // what the messaging contract carries and pairing does not use
        public event EventHandler<DeliveryReceipt>? DeliveryConfirmed;
        public event EventHandler<string>? SessionRequired;
        public event EventHandler<string>? DecryptFailed;
#pragma warning restore CS0067

        /// <summary>
        /// The bytes of every send, in order — a copy, taken under the lock the sends take: catch-ups go on in the background
        /// after a pairing, and reading the live list while they added to it threw "Collection was modified".
        /// </summary>
        public IReadOnlyList<byte[]> Payloads
        {
            get { lock (Sent) return _payloads.ToList(); }
        }

        private readonly List<byte[]> _payloads = [];

        /// <summary>Forget every send so far, under the same lock.</summary>
        public void ClearSent()
        {
            lock (Sent)
            {
                Sent.Clear();
                _payloads.Clear();
            }
        }

        public Task<bool> SendAsync(MeshMessage message, byte[] plaintext, CancellationToken cancellationToken = default)
        {
            lock (Sent) { Sent.Add(message); _payloads.Add(plaintext); }
            if (!Peers.TryGetValue(message.RecipientUhid, out var peer)) return Task.FromResult(LoseWhenAbsent);
            if (RefuseFirst > 0) { RefuseFirst--; return Task.FromResult(false); }
            if (LoseNextTo.TryGetValue(message.RecipientUhid, out var lose) && lose > 0)
            {
                LoseNextTo[message.RecipientUhid] = lose - 1;
                return Task.FromResult(true);
            }

            peer.MessageReceived?.Invoke(peer, new MeshMessage
            {
                Id = message.Id,
                SenderUhid = Me,
                RecipientUhid = message.RecipientUhid,
                EncryptedContent = plaintext,   // MessageType left as it arrives on the mesh: "text"
            });
            return Task.FromResult(true);
        }

        public string Me { get; } = me;
        public Task HandleAsync(AetherNet.Protocol.MeshPacket packet, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<int> ProcessOutboxAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task<IReadOnlyList<MeshMessage>> GetInboxAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<MeshMessage>>([]);
        public Task<IReadOnlyList<MeshMessage>> GetOutboxAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<MeshMessage>>([]);
    }
}
