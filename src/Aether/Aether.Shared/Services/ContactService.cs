// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services;

public sealed class ContactService
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    public ContactService(global::Aether.Shared.Cache.ServiceMenu menu)
    {
        _menu = menu;
        _menu.Told += OnTold;
    }

    public async global::System.Threading.Tasks.Task<bool> AddAsync(string tagOrInvite, string via, string? displayName = null)
    {
        var answer = await _menu.CallAsync<bool>(global::AetherNetNodeService.Ipc.NodeOp.ContactAdd, new { tagOrInvite, via, displayName }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventContact);
        return answer;
    }

    public string DisplayName(string? tag)
    {
        var answer = _menu.Call<string>(global::AetherNetNodeService.Ipc.NodeOp.ContactDisplayName, new { tag });
        return answer;
    }

    public bool HasName(string? tag)
    {
        var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.ContactHasName, new { tag });
        return answer;
    }

    public void Remove(string tag)
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.ContactRemove, new { tag }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventContact);
    }

    public bool SetName(string? tag, string? name)
    {
        var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.ContactSetName, new { tag, name }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventContact);
        return answer;
    }

    public static bool TryParseInvite(string? text, out string tag, out byte[]? publicKey)
    {
        var answer = global::Aether.Shared.Cache.ServiceMenu.Now.Call<TryParseInviteAnswer>(global::AetherNetNodeService.Ipc.NodeOp.ContactTryParseInvite, new { text });
        tag = answer.Tag;
        publicKey = answer.PublicKey;
        return answer.Result;
    }

    private sealed record TryParseInviteAnswer(bool Result, string Tag, byte[]? PublicKey);

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventContact: Changed?.Invoke(); break;
        }
    }
}
