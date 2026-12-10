// The app's side of AetherNetService's menu (NodeOp), the package's services the pages hold. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace AetherNet.Browser
{
    public static class CardCss
    {
        public static string Safe(string? written) => global::Aether.Shared.Cache.ServiceMenu.Now.Call<string>(global::AetherNetNodeService.Ipc.NodeOp.CardCssSafe, new { written });
    }

    public static class CardPage
    {
        public static string Render(global::AetherNet.Browser.CardDocument? card, string? who, long sizeBytes, string? downloadPath, global::System.Func<string, string?>? assetPath = null, global::System.Func<string, byte[]?>? fonts = null, string? fontBase = null, bool still = false, bool sample = false)
        {
            var assetPathAnswers = assetPath is null ? null : global::Aether.Shared.Cache.ServiceMenu.Answer(assetPath, global::System.Linq.Enumerable.Select(card?.Blocks ?? [], b => b.ContentHash ?? ""));
            var fontsAnswers = fonts is null ? null : global::Aether.Shared.Cache.ServiceMenu.Answer(fonts, global::AetherNet.Browser.CardLook.FromCard(card).Faces());
            var answer = global::Aether.Shared.Cache.ServiceMenu.Now.Call<string>(global::AetherNetNodeService.Ipc.NodeOp.CardPageRender, new { card, who, sizeBytes, downloadPath, assetPath = assetPathAnswers, fonts = fontsAnswers, fontBase, still, sample });
            return answer;
        }
    }

    public sealed class Deck
    {
        private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

        public Deck(global::Aether.Shared.Cache.ServiceMenu menu)
        {
            _menu = menu;
            _menu.Told += OnTold;
        }

        public bool Drop(string? address)
        {
            var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.DeckDrop, new { address }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDeck);
            return answer;
        }

        public global::AetherNet.Browser.HeldCard? Get(string? address)
        {
            var answer = _menu.Call<global::AetherNet.Browser.HeldCard?>(global::AetherNetNodeService.Ipc.NodeOp.DeckGet, new { address });
            return answer;
        }

        public bool Holds(string? address)
        {
            var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.DeckHolds, new { address });
            return answer;
        }

        public event global::System.Action? Changed;

        private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
        {
            switch (op)
            {
                case global::AetherNetNodeService.Ipc.NodeOp.EventDeck: Changed?.Invoke(); break;
            }
        }
    }

    public sealed class Decks
    {
        public const int LongestName = 32;
        private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

        public Decks(global::Aether.Shared.Cache.ServiceMenu menu)
        {
            _menu = menu;
            _menu.Told += OnTold;
        }

        public bool Add(string? name, string? address)
        {
            var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.DecksAdd, new { name, address }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDecks);
            return answer;
        }

        public static string Clean(string? name) => global::Aether.Shared.Cache.ServiceMenu.Now.Call<string>(global::AetherNetNodeService.Ipc.NodeOp.DecksClean, new { name });

        public bool Drop(string? name)
        {
            var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.DecksDrop, new { name }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDecks);
            return answer;
        }

        public global::AetherNet.Browser.CardDeck? Get(string? name)
        {
            var answer = _menu.Call<global::AetherNet.Browser.CardDeck?>(global::AetherNetNodeService.Ipc.NodeOp.DecksGet, new { name });
            return answer;
        }

        public global::AetherNet.Browser.CardDeck? Make(string? name)
        {
            var answer = _menu.Call<global::AetherNet.Browser.CardDeck?>(global::AetherNetNodeService.Ipc.NodeOp.DecksMake, new { name }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDecks);
            return answer;
        }

        public bool Move(string? name, int by)
        {
            var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.DecksMove, new { name, by }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDecks);
            return answer;
        }

        public bool MoveCard(string? name, string? address, int by)
        {
            var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.DecksMoveCard, new { name, address, by }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDecks);
            return answer;
        }

        public bool Remove(string? name, string? address)
        {
            var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.DecksRemove, new { name, address }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDecks);
            return answer;
        }

        public bool Rename(string? was, string? now)
        {
            var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.DecksRename, new { was, now }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDecks);
            return answer;
        }

        public event global::System.Action? Changed;

        private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
        {
            switch (op)
            {
                case global::AetherNetNodeService.Ipc.NodeOp.EventDecks: Changed?.Invoke(); break;
            }
        }
    }

    public sealed class MeshWebService
    {
        private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

        public MeshWebService(global::Aether.Shared.Cache.ServiceMenu menu)
        {
            _menu = menu;
            _menu.Told += OnTold;
            _menu.Told += OnPartChanged;
        }

        private global::AetherNet.Browser.Deck? _deck;
        public global::AetherNet.Browser.Deck Deck => _deck ??= new global::AetherNet.Browser.Deck(_menu);

        private global::AetherNet.Browser.Decks? _decks;
        public global::AetherNet.Browser.Decks Decks => _decks ??= new global::AetherNet.Browser.Decks(_menu);

        private global::AetherNet.Browser.MyPages? _mine;
        public global::AetherNet.Browser.MyPages Mine => _mine ??= new global::AetherNet.Browser.MyPages(_menu);

        private global::AetherNet.Browser.Wanted? _wanted;
        public global::AetherNet.Browser.Wanted Wanted => _wanted ??= new global::AetherNet.Browser.Wanted(_menu);

        private void OnPartChanged(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
        {
            if (op is global::AetherNetNodeService.Ipc.NodeOp.EventDeck or global::AetherNetNodeService.Ipc.NodeOp.EventDecks or global::AetherNetNodeService.Ipc.NodeOp.EventMyPages or global::AetherNetNodeService.Ipc.NodeOp.EventWanted) _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMeshWeb);
        }

        public string Address(string name)
        {
            var answer = _menu.Call<string>(global::AetherNetNodeService.Ipc.NodeOp.MeshWebAddress, new { name });
            return answer;
        }

        public async global::System.Threading.Tasks.Task<string?> AssetAsync(string? contentHash, global::System.Threading.CancellationToken cancellationToken = default)
        {
            var answer = await _menu.CallAsync<string?>(global::AetherNetNodeService.Ipc.NodeOp.MeshWebAsset, new { contentHash }, cancellationToken: cancellationToken); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMeshWeb);
            return answer;
        }

        public async global::System.Threading.Tasks.Task EnsureReadyAsync(global::System.Threading.CancellationToken cancellationToken = default)
        {
            await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.MeshWebEnsureReady, null, cancellationToken: cancellationToken); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMeshWeb);
        }

        public async global::System.Threading.Tasks.Task<bool> GiveAsync(string? address, global::System.Threading.CancellationToken cancellationToken = default)
        {
            var answer = await _menu.CallAsync<bool>(global::AetherNetNodeService.Ipc.NodeOp.MeshWebGive, new { address }, cancellationToken: cancellationToken); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMeshWeb);
            return answer;
        }

        public async global::System.Threading.Tasks.Task<int> GiveDeckAsync(string? name, global::System.Threading.CancellationToken cancellationToken = default)
        {
            var answer = await _menu.CallAsync<int>(global::AetherNetNodeService.Ipc.NodeOp.MeshWebGiveDeck, new { name }, cancellationToken: cancellationToken); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMeshWeb);
            return answer;
        }

        public async global::System.Threading.Tasks.Task<string?> KeepPictureAsync(byte[] bytes, string mime, global::System.Threading.CancellationToken cancellationToken = default)
        {
            var answer = await _menu.CallAsync<string?>(global::AetherNetNodeService.Ipc.NodeOp.MeshWebKeepPicture, new { bytes, mime }, cancellationToken: cancellationToken); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMeshWeb);
            return answer;
        }

        public void LinkRadio()
        {
            _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.MeshWebLinkRadio, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMeshWeb);
        }

        public async global::System.Threading.Tasks.Task<global::AetherNet.Browser.MeshWebService.MeshPage> OpenAsync(string address, global::System.Threading.CancellationToken cancellationToken = default)
        {
            var answer = await _menu.CallAsync<global::AetherNet.Browser.MeshWebService.MeshPage>(global::AetherNetNodeService.Ipc.NodeOp.MeshWebOpen, new { address }, cancellationToken: cancellationToken); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMeshWeb);
            return answer;
        }

        public async global::System.Threading.Tasks.Task<string?> PublishAsync(string? name, global::System.Threading.CancellationToken cancellationToken = default)
        {
            var answer = await _menu.CallAsync<string?>(global::AetherNetNodeService.Ipc.NodeOp.MeshWebPublish, new { name }, cancellationToken: cancellationToken); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMeshWeb);
            return answer;
        }

        public event global::System.Action? Changed;
        public event global::System.Action<string>? Offered;

        private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
        {
            switch (op)
            {
                case global::AetherNetNodeService.Ipc.NodeOp.EventMeshWeb: Changed?.Invoke(); break;
                case global::AetherNetNodeService.Ipc.NodeOp.EventMeshWebOffered: Offered?.Invoke(global::Aether.Shared.Cache.ServiceMenu.Read<string>(body)); break;
            }
        }

        public record MeshPage(bool Ok, string Address, string? Name, global::AetherNet.Browser.CardDocument? Card, string? AuthorTag, string? RootHash, long Bytes, int Chunks, long Version, bool Remote, bool Own, string? Error);
    }

    public static class MyName
    {
        public const int Longest = 18;

        public static string Clean(string? raw) => global::Aether.Shared.Cache.ServiceMenu.Now.Call<string>(global::AetherNetNodeService.Ipc.NodeOp.MyNameClean, new { raw });

        public static string OrTag(string? name, string aetherTag) => global::Aether.Shared.Cache.ServiceMenu.Now.Call<string>(global::AetherNetNodeService.Ipc.NodeOp.MyNameOrTag, new { name, aetherTag });
    }

    public sealed class MyPages
    {
        public const string Home = "me";
        private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

        public MyPages(global::Aether.Shared.Cache.ServiceMenu menu)
        {
            _menu = menu;
            _menu.Told += OnTold;
        }

        public static string Clean(string? raw) => global::Aether.Shared.Cache.ServiceMenu.Now.Call<string>(global::AetherNetNodeService.Ipc.NodeOp.MyPagesClean, new { raw });

        public string Free(string? wanted)
        {
            var answer = _menu.Call<string>(global::AetherNetNodeService.Ipc.NodeOp.MyPagesFree, new { wanted });
            return answer;
        }

        public global::AetherNet.Browser.WebCard? Get(string? name)
        {
            var answer = _menu.Call<global::AetherNet.Browser.WebCard?>(global::AetherNetNodeService.Ipc.NodeOp.MyPagesGet, new { name });
            return answer;
        }

        public void Move(string? name, int by)
        {
            _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.MyPagesMove, new { name, by }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMyPages);
        }

        public bool Remove(string? name)
        {
            var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.MyPagesRemove, new { name }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMyPages);
            return answer;
        }

        public void Save(global::AetherNet.Browser.WebCard page)
        {
            _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.MyPagesSave, new { page }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMyPages);
        }

        public event global::System.Action? Changed;

        private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
        {
            switch (op)
            {
                case global::AetherNetNodeService.Ipc.NodeOp.EventMyPages: Changed?.Invoke(); break;
            }
        }
    }

    public static class OwnCard
    {
        public static bool Add(global::AetherNet.Browser.CardDocument card, string kind)
        {
            var answer = global::Aether.Shared.Cache.ServiceMenu.Now.Call<AddAnswer>(global::AetherNetNodeService.Ipc.NodeOp.OwnCardAdd, new { card, kind });
            Keep(card, answer.Card);
            return answer.Result;
        }

        private sealed record AddAnswer(bool Result, global::AetherNet.Browser.CardDocument Card);

        public static global::AetherNet.Browser.CardDocument ForPublish(global::AetherNet.Browser.CardDocument card) => global::Aether.Shared.Cache.ServiceMenu.Now.Call<global::AetherNet.Browser.CardDocument>(global::AetherNetNodeService.Ipc.NodeOp.OwnCardForPublish, new { card });

        public static global::AetherNet.Browser.CardDocument Load(string? stored, string? name) => global::Aether.Shared.Cache.ServiceMenu.Now.Call<global::AetherNet.Browser.CardDocument>(global::AetherNetNodeService.Ipc.NodeOp.OwnCardLoad, new { stored, name });

        public static void SetCss(global::AetherNet.Browser.CardDocument card, string? written)
        {
            var answer = global::Aether.Shared.Cache.ServiceMenu.Now.Call<SetCssAnswer>(global::AetherNetNodeService.Ipc.NodeOp.OwnCardSetCss, new { card, written });
            Keep(card, answer.Card);
        }

        private sealed record SetCssAnswer(global::AetherNet.Browser.CardDocument Card);

        public static void SetLook(global::AetherNet.Browser.CardDocument card, string look)
        {
            var answer = global::Aether.Shared.Cache.ServiceMenu.Now.Call<SetLookAnswer>(global::AetherNetNodeService.Ipc.NodeOp.OwnCardSetLook, new { card, look });
            Keep(card, answer.Card);
        }

        private sealed record SetLookAnswer(global::AetherNet.Browser.CardDocument Card);

        public static void SetShader(global::AetherNet.Browser.CardDocument card, string shader)
        {
            var answer = global::Aether.Shared.Cache.ServiceMenu.Now.Call<SetShaderAnswer>(global::AetherNetNodeService.Ipc.NodeOp.OwnCardSetShader, new { card, shader });
            Keep(card, answer.Card);
        }

        private sealed record SetShaderAnswer(global::AetherNet.Browser.CardDocument Card);

        private static void Keep(global::AetherNet.Browser.CardDocument into, global::AetherNet.Browser.CardDocument from)
        {
            into.Version = from.Version;
            into.Title = from.Title;
            into.Blocks = from.Blocks;
        }
    }

    public static class PageAssets
    {
        public const string WebFontBase = "_content/AetherNet.Browser/fonts/";
    }

    public static class PagePhoto
    {
        public const int MostBytes = 120 * 1024;
        public const int MostPerPage = 12;

        public static bool IsUsable(string? mime, byte[]? bytes) => global::Aether.Shared.Cache.ServiceMenu.Now.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.PagePhotoIsUsable, new { mime, bytes });

        public static string Size(long bytes) => global::Aether.Shared.Cache.ServiceMenu.Now.Call<string>(global::AetherNetNodeService.Ipc.NodeOp.PagePhotoSize, new { bytes });
    }

    public static class QrSvg
    {
        public static byte[] Png(string payload, int pixelsPerModule = 12) => global::Aether.Shared.Cache.ServiceMenu.Now.Call<byte[]>(global::AetherNetNodeService.Ipc.NodeOp.QrSvgPng, new { payload, pixelsPerModule });

        public static string Render(string payload, string dark = "#16232f", string light = "#ffffff", string accent = "#2196F3", bool withMark = true, string? mark = null) => global::Aether.Shared.Cache.ServiceMenu.Now.Call<string>(global::AetherNetNodeService.Ipc.NodeOp.QrSvgRender, new { payload, dark, light, accent, withMark, mark });
    }

    public sealed class Wanted
    {
        private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

        public Wanted(global::Aether.Shared.Cache.ServiceMenu menu)
        {
            _menu = menu;
            _menu.Told += OnTold;
        }

        public bool Add(string? address)
        {
            var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.WantedAdd, new { address }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventWanted);
            return answer;
        }

        public bool Holds(string? address)
        {
            var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.WantedHolds, new { address });
            return answer;
        }

        public bool Remove(string? address)
        {
            var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.WantedRemove, new { address }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventWanted);
            return answer;
        }

        public event global::System.Action? Changed;

        private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
        {
            switch (op)
            {
                case global::AetherNetNodeService.Ipc.NodeOp.EventWanted: Changed?.Invoke(); break;
            }
        }
    }

}

namespace AetherNet.Mesh
{
    /// <summary>
    /// This phone's identity, as AetherNetService holds it. What it says (its tag, how it is protected) is the app's state,
    /// <c>Aether.Shared.State.Said.IdentityState</c>, which screens read and redraw from.
    /// </summary>
    public interface IIdentityService
    {
    }

    /// <summary>The IIdentityService AetherNetService answers, through its menu.</summary>
    public sealed class IdentityServiceFromService : IIdentityService
    {
        private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

        public IdentityServiceFromService(global::Aether.Shared.Cache.ServiceMenu menu)
        {
            _menu = menu;
        }

    }

    /// <summary>What happened, in the order a phone's links are made and lost: AetherNetService's own kinds, by number.</summary>
    public enum LinkMomentKind
    {
        Started = 0,
        Unlocked = 1,
        RadioUp = 2,
        RadioDown = 3,
        Linked = 4,
        Unlinked = 5,
        Here = 6,
        Gone = 7,
    }

    /// <summary>
    /// One moment in how this phone reaches others, as AetherNetService's mesh keeps it: when, what, on which radio, with
    /// whom, and for an end how long it lasted and why. The service's own record, carried with its own names.
    /// </summary>
    public sealed record LinkMoment(
        global::System.DateTimeOffset At,
        LinkMomentKind Kind,
        string? Radio = null,
        string? Peer = null,
        global::System.TimeSpan? Lasted = null,
        string? Why = null);

    /// <summary>A person this phone reaches right now, since when and over which radios, as the service says.</summary>
    public sealed record PersonHere(string Peer, global::System.DateTimeOffset Since, global::System.Collections.Generic.IReadOnlyList<string> Radios);

    /// <summary>
    /// How this phone reaches others. What the mesh says (linked or not, over which radio, who is here, what happened) is
    /// the app's state, <c>Aether.Shared.State.Said.RadioMeshState</c>, which screens read and redraw from.
    /// </summary>
    public interface IRadioMesh
    {
        bool IsReachable(string aetherTag);
        event global::System.Action? Changed;
    }

    /// <summary>The IRadioMesh AetherNetService answers, through its menu.</summary>
    public sealed class RadioMeshFromService : IRadioMesh
    {
        private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

        public RadioMeshFromService(global::Aether.Shared.Cache.ServiceMenu menu)
        {
            _menu = menu;
            _menu.Told += OnTold;
        }

        public bool IsReachable(string aetherTag)
        {
            var answer = _menu.Call<bool>(global::AetherNetNodeService.Ipc.NodeOp.RadioMeshIsReachable, new { aetherTag });
            return answer;
        }

        public event global::System.Action? Changed;

        private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
        {
            switch (op)
            {
                case global::AetherNetNodeService.Ipc.NodeOp.EventRadioMesh: Changed?.Invoke(); break;
            }
        }
    }

    public interface IRadioSetup
    {
        global::System.Threading.Tasks.Task<global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Mesh.RadioStatus>> CheckAsync();
        global::System.Threading.Tasks.Task<global::AetherNet.Mesh.RadioStatus> RequestAsync(string radioName);
    }

    /// <summary>The IRadioSetup AetherNetService answers, through its menu.</summary>
    public sealed class RadioSetupFromService : IRadioSetup
    {
        private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

        public RadioSetupFromService(global::Aether.Shared.Cache.ServiceMenu menu)
        {
            _menu = menu;
        }

        public async global::System.Threading.Tasks.Task<global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Mesh.RadioStatus>> CheckAsync()
        {
            var answer = await _menu.CallAsync<global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Mesh.RadioStatus>>(global::AetherNetNodeService.Ipc.NodeOp.RadioSetupCheck, null);
            return answer;
        }

        public async global::System.Threading.Tasks.Task<global::AetherNet.Mesh.RadioStatus> RequestAsync(string radioName)
        {
            var answer = await _menu.CallAsync<global::AetherNet.Mesh.RadioStatus>(global::AetherNetNodeService.Ipc.NodeOp.RadioSetupRequest, new { radioName });
            return answer;
        }
    }

    public interface IWifiDirectGroup
    {
        global::System.Threading.Tasks.Task<global::AetherNet.Mesh.WifiDirectCredentials?> HostAsync(global::AetherNet.Mesh.WifiDirectCredentials? wanted, global::System.Threading.CancellationToken cancellationToken = default);
        global::System.Threading.Tasks.Task LeaveAsync();
        event global::System.Action<string>? Status;
    }

    /// <summary>The IWifiDirectGroup AetherNetService answers, through its menu.</summary>
    public sealed class WifiDirectGroupFromService : IWifiDirectGroup
    {
        private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

        public WifiDirectGroupFromService(global::Aether.Shared.Cache.ServiceMenu menu)
        {
            _menu = menu;
            _menu.Told += OnTold;
        }

        public async global::System.Threading.Tasks.Task<global::AetherNet.Mesh.WifiDirectCredentials?> HostAsync(global::AetherNet.Mesh.WifiDirectCredentials? wanted, global::System.Threading.CancellationToken cancellationToken = default)
        {
            var answer = await _menu.CallAsync<global::AetherNet.Mesh.WifiDirectCredentials?>(global::AetherNetNodeService.Ipc.NodeOp.WifiDirectGroupHost, new { wanted }, cancellationToken: cancellationToken);
            return answer;
        }

        public async global::System.Threading.Tasks.Task LeaveAsync()
        {
            await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.WifiDirectGroupLeave, null);
        }

        public event global::System.Action<string>? Status;

        private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
        {
            switch (op)
            {
                case global::AetherNetNodeService.Ipc.NodeOp.EventWifiDirectGroupStatus: Status?.Invoke(global::Aether.Shared.Cache.ServiceMenu.Read<string>(body)); break;
            }
        }
    }

    public sealed class ProxyDirectory
    {
        private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

        public ProxyDirectory(global::Aether.Shared.Cache.ServiceMenu menu)
        {
            _menu = menu;
            _menu.Told += OnTold;
        }

        public event global::System.Action? Changed;

        private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
        {
            switch (op)
            {
                case global::AetherNetNodeService.Ipc.NodeOp.EventProxies: Changed?.Invoke(); break;
            }
        }
    }

}
