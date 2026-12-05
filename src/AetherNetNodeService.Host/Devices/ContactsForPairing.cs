// SPDX-License-Identifier: MIT
namespace AetherNetNodeService.Host.Devices;

/// <summary>
/// The person's contacts, read on the device that pairs and added on the new one, through <see cref="ContactService"/>
/// as if the person had added each there themselves.
/// </summary>
public sealed class ContactsForPairing(ContactService contacts) : IPairedContacts
{
    /// <summary>How a contact handed over by another of the person's devices says it arrived.</summary>
    public const string Via = "your device";

    /// <inheritdoc />
    public IReadOnlyList<PairedContact> Export() =>
        contacts.Contacts
            .Where(c => c.AddedByMe)
            .Select(c => new PairedContact(c.Tag, c.PublicKey, string.IsNullOrWhiteSpace(c.DisplayName) ? null : c.DisplayName))
            .ToList();

    /// <inheritdoc />
    public async Task ImportAsync(IReadOnlyList<PairedContact> handed, string fromDevice)
    {
        ArgumentNullException.ThrowIfNull(handed);
        foreach (var contact in handed)
        {
            // With the key where there is one, so the contact is the one the other device knows and not merely a tag.
            var invite = contact.PublicKey is { Length: > 0 } key ? ContactService.BuildInvite(contact.Tag, key) : contact.Tag;
            await contacts.AddAsync(invite, Via, contact.Name).ConfigureAwait(false);
        }
    }
}
