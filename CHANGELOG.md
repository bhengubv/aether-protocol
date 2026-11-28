# Changelog

All notable changes to `aether-protocol` are documented in this file.

Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).
Versioning: [Semantic Versioning](https://semver.org/spec/v2.0.0.html) —
see [VERSIONING.md](VERSIONING.md) for wire-break promotion rules.

---

## [Unreleased]

## [3.4.1] — 2026-11-28

**Wi-Fi Aware carries data.** It found other phones and never carried a byte to them: Android refused every data
path with "Port and transport protocol information can only be specified on a secure link", because the side that
publishes named its port on an open path, which Android allows only on a secure one. Seen on two Pixel 7a phones,
on Android 16 and Android 17. The repair is in the Android Wi-Fi Aware transport alone; compared member by member
with 3.4.0's six DLLs, nothing is added, removed or renamed on any target.

### Fixed

- **The data path comes up.** The publisher no longer names a port. Both ends use 8889 by agreement: the side that
  dials uses the port Android reports when the peer advertised one, 8889 when it reports 0, and logs and refuses a
  number that is not a TCP port (`WifiAwarePort`).
- **One request per peer, let go exactly once.** Every data path keeps its own network request
  (`WifiAwareDataPaths`), so each is released once: when the path is lost, when Android cannot bring it up (now
  after 30 seconds rather than never), when its connection ends, or when the radio stops. A repeated hello,
  announcement or network callback no longer starts another connection.
- **A path that drops is asked for again, a few times:** after 3, 10 and 30 seconds, then not until the peer is
  found again or the mesh next brings the radio up. A link that lasted 30 seconds starts the count again
  (`WifiAwareRetry`).
- **One attach at a time.** Linking again while Aware is attaching or up no longer attaches another session; it
  asks again for the peers it has found that have no path. A stopped radio can link again (`WifiAwareAttachGate`).
- **Only the connection goes over Aware.** The dialled socket alone is bound to the Aware network; binding the
  whole process for the connect is kept only as a fallback, one connect at a time, with the process's network put
  back afterwards. The peer's IPv6 link-local scope is kept, and a connect is bounded and can be cancelled: 10
  seconds, three tries.
- **Connections clean up after themselves.** An older connection closing no longer unlinks the newer one that
  replaced it (`WifiAwarePeerLinks`). The first ERID is written inside the socket's own lifetime, so one that
  cannot be written still closes the socket. Frames are written one at a time, and a peer that vanished without a
  word is noticed in about half a minute.
- **Aware needs Android 10.** On Android 8 and 9 it found people and could never carry anything to them, so there
  it now says it is unavailable.
- **42 new tests, 69 in all in `AetherNet.Transport.Tests`:** port 0, advertised and impossible ports, repeated
  and concurrent announcements, requests released once, an older connection closing after its replacement took
  over, and one attach at a time. The five classes named above hold that logic apart from Android, and the tests
  compile them from `src/`. Putting three of the old behaviours back fails five of the tests.

### Apps: AetherNetService 1.7 (8)

- **Built on AetherNet 3.4.1:** four files from `309d876`, on .NET 10.0.15. The `-64bit` (`arm64-v8a`) and
  `-32bit` (`armeabi-v7a`) APKs are signed with the same key as 1.2 to 1.6; the `-64bit` (x64) and `-32bit` (x86)
  Windows setups are not code-signed, like every Windows build so far.
- **It comes back by itself after the phone restarts or the service is updated.** Before it, nothing restarted the
  node: after either, the phone was off the mesh until somebody opened Aether (the P30, 2026-10-24). Now
  `RestartReceiver`, not exported, starts the mesh link's foreground service when the phone sends `BOOT_COMPLETED`
  or `MY_PACKAGE_REPLACED`, and the service declares `RECEIVE_BOOT_COMPLETED`: the manifest differs from 1.6's by
  these two only. On Huawei phones, EMUI's App launch has to allow AetherNetService.
- **Aether stays at 1.6**, on the v3.4.0 page. Nothing it asks of the service changed: since 1.6's `de57537`, the
  only code that moved is the Aware transport and the restart receiver.
- **Released without device tests.** Nobody has run the Wi-Fi Aware data path, delivery over it or recovery after
  a drop on any device, nor the restart after a reboot or an update, nor the Windows setups.

---

## [3.4.0] — 2026-10-22

**The node now does what the Aether app did.** Chat, calls and group calls, casting, Aware, SOS and Quiet help,
the panic wipe, contacts, identity, provisioning and the Lab run inside the node — `AetherNetNodeService.Host` and
its Android binding — and every member the app's pages use is one request on the node's menu, `NodeOp`. An app
building on the package asks AetherNetService for all of it, over the binder on Android and the named pipe on
Windows, and keeps only its screens and a cache. Compared member by member with 3.3.1's six DLLs, nothing is
removed or renamed on any target: the .NET 10 targets add 166 public types (179 on Android), the .NET 9 targets
add only the menu's new lines, and no number on the menu moves.

### Added

- **The menu grows from 24 lines to 506.** `NodeOp` keeps every number 3.3.1 had — the node's own requests, 1 to
  18, and its pushes, 100 to 105 — and adds 415 requests and 67 pushes for the members of the classes that joined
  the node. Pushes stay between 100 and 199; requests take every other number, up to 533.
- **`NodeAnswers` answers them** (`Knows`, `AnswerAsync`), over the binder and the named pipe alike, after the
  same grant check as the node's own requests, and raises `Told` with whatever changed, which both carry to the
  app as pushes. On the pipe they are answered beside the node's own requests rather than in turn, so a request
  that waits on a person — a call being answered — does not hold up the app's next one.
- **The named pipe carries numbers above 254.** A call's kind is one byte, and 279 of the new numbers do not fit in
  it. Such a call travels as kind 255 (`PipeFrames.Wide`) with its number in the body's first four bytes,
  little-endian, ahead of the argument; `PipeFrames.Call` reads either form. A call numbered 254 or below travels
  exactly as it did. The binder needed no change: its transaction code is already an `int`.
- **The classes themselves, on .NET 10 only**, as in the node's own projects. On `net10.0` and both `net10.0-*`
  targets: the Host's `Services` and `Data` — `ChatService`, `CallService`, `GroupCallService`, casting to DLNA and
  UPnP renderers, `AwareService`, `SosService`, `QuietHelpService`, `PanicWipeService`, `ContactService`,
  `IdentityService`, `Provisioning`, `AttachmentService`, `WatchService`, `WarmUpService`, an Opus voice codec, the
  node's store (`AetherStore`) and the Lab's services. On `net10.0-android`, twelve Android pieces: the call
  service and incoming-call screen, the device-admin receiver and provisioning activities, the proximity lock, app
  share, audio and video I/O, the Keystore vault, the multicast hold, the gateway service and a logcat logger. The
  `net9.0` targets carry what they carried in 3.3.1, and the longer menu.
- **Two dependencies**, on the targets that use them: Concentus 2.2.2, a managed Opus codec, for calls' voice, on
  the .NET 10 targets; and Xamarin.AndroidX.Core 1.16.0.3 on `net10.0-android`.

### Changed

- **The node answers from the start.** It answered its menu only once its whole warm-up was over, so an app asking
  during it was told the node was still starting; now it answers at once. Each class it listens to is listened to
  on its own, so one that will not start is logged and the rest are still heard. And the classes that joined from
  the app take the node's own identity, not the one an app holds, which by design never gives out a key derived
  from it — with the app's, chat, calls, group calls, the Circle and the fast radio did not start. Found on a P30.
- **Nothing in the package is named a sample or a demo.** The classes that joined kept the app's words for them;
  they were renamed before they first shipped, so no published name changes. The Lab's classes are
  `XxxLabService` (`BreadcrumbsLabService`, `DtnLabService`, …), the three-node mesh behind the Lab's Mesh page is
  `MeshLabService`, the Lab's adapters are `LabLocalNodeProvider` and `LabOfflineApiClient`, and the in-process
  node's seams are `InProcessNodeLinkSource` and `InProcessNodeMessaging`. Comments that called the app "the
  sample" now name the Aether app.

### Apps: Aether and AetherNetService 1.4 (5)

- **Aether is a thin client of AetherNetService.** Its pages ask the menu; it keeps its screens and a cache of what
  the service last pushed. The app no longer carries AetherNet, SQLite, QRCoder, Concentus or libsodium, nor the
  radios' permissions, which AetherNetService declares. **AetherNetService 1.4 builds on AetherNet 3.4.0**, so it
  answers the whole menu.
- **Updating from 1.3 or earlier** keeps the phone's AetherTag, which AetherNetService holds. It does not bring
  across the chats, contacts and settings the older app kept in its own database: AetherNetService starts with an
  empty store, so the welcome screens show again. The older app's files stay in its folder, unused.
- **The app is `src/Aether`,** no longer `samples/AetherNet.Sample`: projects Aether, Aether.Shared, Aether.Web and
  Aether.Tests, and the APK carries `Aether.dll` and `Aether.Shared.dll`. Its application id, name and signing key
  are unchanged, so an older Aether updates in place.
- **Its main screen has one Android name for good,** `com.bhengubv.aethernet.MainActivity`. 1.2's and 1.3's was
  generated from the old namespace (`crc64834c013ef060f0cf.MainActivity`), so this update changes it once; a launcher
  that keeps shortcuts by name may need Aether's shortcut adding again.
- **1.5 (6), added on 2026-10-22: every app in a 64-bit and a 32-bit build.** Wear OS watches and the cheapest
  phones run a 32-bit Android and refuse an APK with 64-bit code only, and every AetherNetService before it, 1.1 to
  1.4, carried `arm64-v8a` alone. 1.5 is six files, one architecture each: Aether and AetherNetService as `-64bit`
  (`arm64-v8a`) and `-32bit` (`armeabi-v7a`) APKs, and AetherNetService's Windows setup as `-64bit` (x64) and
  `-32bit` (x86). AetherNetService's 32-bit APK carries our own 32-bit build of libsodium, beside the 64-bit one.
  Nothing else changed from 1.4.
- **1.6 (7), added on 2026-10-23: the phone's own prompts, right where you are, and Aether's home has its layout
  again.** Allow and Switch on on the welcome's radios did nothing in 1.4 and 1.5, and Settings' permission lines and
  "Put it right" on Aware and Quiet help opened AetherNetService's App info. Now each has AetherNetService put up the
  phone's own prompt over the page: Android's "Allow?" for what is missing, its "turn on Bluetooth?", or, from
  Android 10, its panel for NFC, Wi-Fi or the internet. It does so from one see-through screen, `AskActivity`, which
  answers only an app signed like it; Aether opens it for a result (`IAetherNetServiceSettings.Ask`) with a radio,
  "Aware", "Quiet help" or a permission's name, and what is asked for, per name and Android version, is `RadioAsk`.
  Location is asked for precise and approximate together, and AetherNetService declares `ACCESS_COARSE_LOCATION`:
  from Android 12 the phone answers a request for precise alone with nothing at all. Two things still open the
  phone's settings, because the phone has no prompt for them: a permission denied with "don't ask again"
  (AetherNetService's App info), and Location switched off (no Location prompt without Google's services); a
  permission already allowed opens App info, where it can be changed. Aware starts listening as soon as its
  permission is allowed, as the mesh's radios do, rather than at the service's next start (`PermissionAllowed` on
  `MeshNodeLinkSource`). When AetherNetService does not answer, Aether
  says so in words and logs the exception, which it used to show — a release build's resource key. And Aether 1.4
  and 1.5 showed their home unstyled: they were built with `MainLayout`'s scoped styles left in `obj` from before the
  rename, under a scope id the code no longer used; 1.6 is built with the right ones. The six files on the page now
  are built from `de57537`, put up on 2026-10-24 with five more things put right: Settings offers Switch on under a
  radio whose switch is off; Quiet help's page, left open, shows Bluetooth back once it is on again; Aware listens
  for Bluetooth devices again once Bluetooth is back on; when a radio waits on both a permission and its switch, the
  welcome says what Allow is for ("needs permission to find phones nearby") and names the switch once the permission
  is allowed; and a Quiet help session that ends takes only its call for help off the air, where it used to stop
  Aware listening as well. 1.6 was put on the page twice before, from `ca9f019`, with only the welcome changed, and
  from `9fdb4ea`; those twelve files are kept there, renamed `-ca9f019` and `-9fdb4ea`.

---

## [3.3.1] — 2026-10-07

### Fixed

- **The mesh browser's scripts and typefaces now ship with the package.** A page drawn inside an app links
  them by URL — `_content/AetherNet.Browser/js/aether-shader.js`, the fonts, the photo and writing scripts —
  and until now the package carried them only embedded in the assembly, for pages handed to a phone with no
  internet. An app building on the package therefore had nothing at those URLs: the pages drew, unstyled and
  without their scripts. This only went unnoticed because the sample built the browser from `src/`, where
  the files were served from the project itself. All ten files now travel as static web assets, served at
  the same `_content/AetherNet.Browser/` path they always had, so pages written against the project work
  unchanged against the package. The public API is identical to 3.3.0 on all six targets.

---

## [3.3.0] — 2026-10-06

**One package, one assembly.** `AetherNet` is now a single `AetherNet.dll` per target framework, not
thirty-seven assemblies travelling in one package — and nothing else is published beside it.

### Changed

- **`AetherNet.dll` is the whole protocol.** The thirty-seven library projects in `src/` are compiled
  into one assembly by including their source directly; `src/` itself is unchanged and still builds
  project by project for the tests and the apps. Before it was done, every way the code could depend on
  being split was checked: nothing loads an assembly by name, nothing scans its own assembly for types,
  nothing hard-codes an assembly name, and every embedded resource already carried an explicit name.
- **The public API is the same.** Compared member by member against 3.2.0's thirty-seven assemblies, on
  all six target frameworks: every public type, method and field is present, under the same name and
  namespace. The only difference is on Android, where the build generates an empty `Resource` class into
  each library — three libraries had one each, one library has one (`AetherNet.Browser.Resource`).
  Nothing could have used them; they have no members.
- **No pointer packages.** The twenty-three ids that pointed at `AetherNet` at 3.2.0 are not published
  again. They stay on nuget.org at 3.2.0 and keep restoring, but they resolve `AetherNet 3.2.0`, not
  this. **To get 3.3.0, reference `AetherNet` directly** — namespaces are unchanged, so it is a one-line
  change in the project file and none in code.
- **Rebuild against it.** Code compiled against 3.2.0 bound to `AetherNet.Core.dll`, `AetherNet.Messaging.dll`
  and the rest; those files no longer exist. A project that references `AetherNet` 3.3.0 and rebuilds needs
  no change at all. A library compiled against 3.2.0 and used, unrebuilt, beside 3.3.0 will fail to find
  its assemblies at runtime.
- **One Windows floor for one assembly.** The node client declared Windows 10.0.17763 and the Windows
  transport took its framework's 10.0.19041; one assembly carries one, so it is 10.0.17763, which
  excludes nobody the node client served. The build raises no platform warning on any Windows target,
  so nothing in the transport needs the newer version.

### Fixed

- **A name that only clashed once everything was one assembly.** `PeerSession` meant BitTorrent's own
  `PeerWire.Handshake` and wrote `Handshake`; `AetherNet.Core` has a namespace `AetherNet.Handshake`.
  While they were separate assemblies BitTorrent never saw Core, so they never met. In one assembly C#
  resolves the name to the namespace first — an enclosing namespace's members are looked up before a
  file's `using` directives — and nothing in a build file can change that order. One line now says
  `PeerWire.Handshake`; behaviour is identical, and the BitTorrent suites (132 tests) pass.
- **Licence notices travel with what they cover.** The package carries Aether Aware, ported from
  Fieldwatch under MIT, and embeds the mesh browser's two typefaces, licensed under the SIL Open Font
  License — and until now it shipped the code and the fonts without either notice. Both are in the
  package under `licenses/`.

---

## [3.2.0] — 2026-10-06

**Thirty-two packages become one.** Not four. The request was for one package, and four was a judgement call
nobody asked for.

### Changed

- **`AetherNet` is the package.** It carries every assembly in the tree: messaging, every transport including
  WebRTC, crypto, storage, the SQLite-backed stores, Aether Aware, and the client for talking to
  AetherNetService. Thirty-two was never chosen — every project was packable by default, so the folder layout
  silently became the package layout. Four, at 3.1.x, was chosen: WebRTC drags SIPSorcery, SQLite drags a native
  binary per platform, the node client serves a different audience. Exactly one of those three arguments was
  good, and the person who had asked for one package was never shown the choice. So: one.
- **What that costs, named rather than hidden.** Referencing `AetherNet` now brings **SIPSorcery** and a
  **native SQLite** whether you use them or not. It also pins **BouncyCastle 2.7.0**: SIPSorcery requires it,
  the tree was on 2.4.0, and NuGet refuses the downgrade — so folding WebRTC in forces the newer one on
  everybody. `AetherNet.Security`'s X25519 is the only thing in the tree that touches BouncyCastle, and its
  1,427 fixtures — X3DH, the ratchet, the identity vectors — pass unchanged on 2.7.0.
- **What it gains: reach.** The WebRTC transport and the SQLite stores now ship for **Android and Windows**.
  `AetherNet.WebRtc` and `AetherNet.Sqlite` targeted `net9.0;net10.0` only, so a phone app could never get
  either from NuGet at all — the split was not only unasked for, it was taking something away.
- **All 23 former ids are published at 3.2.0 as pointers** — no `lib/`, one dependency on `AetherNet`, a README
  on each page saying so. `AetherNet.Core`, `AetherNet.Node`, `AetherNet.WebRtc`, `AetherNet.Sqlite` and the
  rest all restore and compile exactly as before. They are a migration layer, not a design: once consumers have
  moved they can be deprecated, and the answer to "how many packages" becomes one with nothing after it.

---


## [3.1.1] — 2026-10-06

**The signing entity on every package.** `<Authors>` read `The Other Bhengu (Pty) Ltd t/a The Geek
Network`, which is the name of the ecosystem and not the legal entity. The entity is
**The Other Bhengu (Pty) Ltd t/a The Geek**, as `CLAUDE.md` and `branding.md` have both specified all
along — "The Geek Network" is explicitly noted there as a product name and *not* a legal entity.

3.1.0 reached nuget.org carrying the wrong one, and a published version cannot be corrected in place:
the registry will not hard-delete, so a new number is the only honest fix. Nothing else changed — no
code, no API, no wire format. If you are on 3.1.0 there is no functional reason to move, only a
correct attribution.

### Fixed

- The entity name in `Directory.Build.props`, and in the thirteen other places that carried it —
  package metadata, the Kotlin, Rust, TypeScript, Python and ArkTS manifests, three package READMEs,
  the IETF draft and the SARB submission. The ecosystem name "The Geek Network" is untouched wherever
  it genuinely means the network.
- **Every one of the twenty old package ids moves to 3.1.1 as well.** Folding thirty-two packages into
  four left the twenty folded-in ids sitting at 3.0.0, which is not a smaller surface — it is twenty
  packages that quietly stopped. `AetherNet.Core 3.0.0` was still the newest `AetherNet.Core` anybody
  could see, with nothing on its page saying where the code had gone, and a consumer bumping to 3.1.1
  simply found no such version. Each id is now published at 3.1.1 as a **pointer**: no `lib/` of its
  own, one dependency on the bundle that carries its assembly — `AetherNet`, or `AetherNet.WebRtc` for
  the WebRTC transport — and a README saying so on the package page. So `PackageReference
  Include="AetherNet.Core" Version="3.1.1"` restores and compiles exactly as it always did, the links
  between the old ids resolve again, and because a pointer ships no assemblies, nothing is ever carried
  twice. Verified by building and running a consumer that references three of the old ids and loads
  types from each.


## [3.1.0] — 2026-10-06

**Quiet help reaches the phones standing next to you — on any phone, for nothing — and Aether Aware has a
screen.** A cry for help now goes out over Bluetooth from a handset with no Bluetooth 5 and no registered
Bluetooth SIG id, because it is sent in two halves. Aware, which names what is around a person and notices
what keeps up with them, is no longer only true in a log: it crosses the node contract and has a screen. Both
of the ways somebody actually reaches for help in trouble — the power button and shaking the phone — are
wired. And three features that had been silently dead were found and fixed, which turned into a sweep of every
swallowed failure in the tree.

### Added

- **Quiet help fits a standard Bluetooth advert, on any phone.** A help message is 23 bytes and a standard
  advert holds 31, but AetherNet's own 128-bit service id eats 16 of them — so until now the message only
  fitted Bluetooth 5's extended advert, and a phone without it reached guardians over the mesh and nobody in
  the room. A standard advert has a **scan response** behind it with its own 31 bytes, and asking for it is
  what an ordinary scan already does, so a listening phone is handed both halves as one reading: ten bytes in
  the advert under `61657468-6572-0010-0000-…`, thirteen in the scan response under `…-0010-0001-…` — two ids,
  because a reading holds one lot of service data per id and they would otherwise overwrite each other.
  `HelpAdvertForm.AetherNet128Pair`, `HelpAdvert.BuildPair`, and reassembly by length: 23 bytes is the whole
  message, 10 is a half awaiting its tail, and half a message reports nothing rather than something wrong.
  **No Bluetooth 5, no registered id, no fee** — and it is the default. Containers are preferred by reach now.
  Measured on a P30, which cannot send the extended advert and sends this one. The one limit: the second half
  only reaches a scanner doing an active scan, which is what Android does by default.
- **Aether Aware on the node contract, and a screen for it** — `AwareReport`, `AwareThing`, `AwareRadio`,
  `AwareCloseness`, `INodeAwareSource`, `NodeOp.GetAware = 18` and `EventAware = 105`, over both the Android
  binder and the Windows named pipe. The contract carries a dish, not a test tube: a name, what kind of thing
  it is in plain words, which radio heard it, and how close in three steps — in this room, nearby, somewhere
  about — because a radio's loudness is a poor ruler and three steps is about what it can honestly carry. No
  addresses, no decibels, no vendor OUIs: that is how it is worked out, not what anybody wants to read. The
  node does the hearing, the naming and the deciding what has followed, so every app is told the same thing
  and none has to know what a signature pack is. The screen leads with what has kept up with the person and
  says plainly that it is either theirs or somebody's way of following them, then what is around, then what
  has just left. Aware only ever reports: it is switched on and off like any other radio, in the radio list.
- **Asking for help without opening anything** (`AndroidHelpTriggers`) — the power button pressed several
  times, and shaking the phone, both working with the screen locked and the app closed. Android gives no app
  the power button, so what is counted is the screen going on and off, which is what that button does; the
  shake is the accelerometer at the slowest rate that still catches one, listened to only while that trigger
  is on. Both carry the hold the person chose, and a second trigger inside that hold calls the whole thing off
  — which is what somebody does when their pocket has just asked for help on their behalf.

- **Every radio has its own switch, under the one AetherNet switch.** Aether's Settings list AetherNetService's radios,
  each with a switch and plain words for both states — what it does on, what is lost off — so a person decides knowing
  both; the AetherNet switch above still turns every nearby radio off or on at once. Every radio is on until switched
  off. A setting of the device, like the AetherNet switch: `IAetherNodeClient.SetRadioAsync`, `RadioStatus.On`,
  `NodeOp.SetRadio = 12`, kept by AetherNetService in `radios-off` beside the identity and applied by restarting
  (`INodeRadios`, `IRadioSwitches`); a switched-off radio stays down and says so, and Wi-Fi Direct off means no group.
  Older services, which never say, read as every radio on. Aether manages AetherNetService's settings as well as its own
  on every system: on a computer, its "page" is its folder (`WindowsAetherNetServiceSettings`).
- **Windows radios.** AetherNetService on Windows runs the phone's radio mesh with the computer's radios
  (`WindowsRadioMesh`): Wi-Fi Direct, Bluetooth, Wi-Fi Aware, the internet relay, the network the computer is on, and
  tap-to-add — only LoRa and NearLink are not there. Wi-Fi Aware is listed with why it cannot come up (Windows gives
  programs no Wi-Fi Aware); Bluetooth and tap-to-add say when Windows has Bluetooth off, and where to switch it on.
  **The dev PC and the Pixel chatted over the Wi-Fi both are on**, through their AetherNetServices: each message arrived
  and was confirmed delivered in under a second, both ways.

- **AetherNetService on Windows — the same split as on a phone.** AetherNetService's Windows head runs with no
  window and owns the computer's identity; Aether on Windows is now a thin client of it, as on Android, instead of
  running the node itself. Apps reach it over a named pipe, one per person signed in
  (`\\.\pipe\AetherNetService-<SID>`, `PipeOptions.CurrentUserOnly`), carrying the binder's own calls and `NodeWire`
  bytes (`AetherNetNodeService.Pipe`: `PipeNodeServer`, `PipeNodeClient`, `PipeNodeConnector`). An app finds it through
  the App Paths entry AetherNetService writes for itself and starts it when nothing answers
  (`AetherNetNodeService.Windows`: `WindowsNodeLauncher`); the recovery words wait for Windows Hello
  (`WindowsOwnerCheck`). The key is sealed by Windows for the person signed in (DPAPI) in
  `%LOCALAPPDATA%\AetherNetService`, with the service's log beside it. Run on the dev PC: no window, about 100 MB,
  minted its AetherTag on first start and answered over the pipe. No Windows radios yet — the node keeps identity,
  sessions and messages, and reaches nobody until `AetherNet.Transport.Windows` is wired into a radio mesh.

- **Signed, versioned, content-addressed cards** (`src/AetherNet.Cards/`) + **authenticated directory
  bindings** (`src/AetherNet.Content/`). A card binds a name to a content-addressed blob with an Ed25519
  signature. `DirectoryService` accepts a signed `NamePublish` only when the signature verifies over the
  canonical `NameBindingCodec` body and the version strictly increases, and it **files each authenticated
  binding under a slot the directory derives from the signing key** —
  `ScopedSlot(verifier.DeriveScope(author), Hash(name))`. Because the slot is scope-bound and the scope
  comes from the key, a name is owned exclusively by the key whose scope (AetherTag) matches it: a carrier
  can neither substitute nor roll back a card, and **cannot squat another author's name slot** (there is
  no shared slot to race for). `AetherNet.Content` stays crypto-free — signature verification and scope
  derivation are injected via `INameBindingVerifier` (Ed25519 + AetherTag impl in `AetherNet.Cards`),
  wired by `AddCards()`. No new packet type (rides `NamePublish`); **backward-compatible** — unsigned
  publishes are unchanged.
- **`aether://` resolver** (`src/AetherNet.Cards/AetherResolver.cs`, `IAetherResolver`). Resolves an
  `aether://<tag>/<name>` URI — via the existing `AetherUri` grammar (authority = `AetherNetTag`, path =
  resource) — to the verified `Card` its tag owner published. Because each authenticated binding is filed
  under a key-derived slot scoped by the author's tag, a card is reachable from the tag in the URI alone,
  and the resolver re-checks the resolved key against the tag (`AetherNetTag.Verify`) as defence in depth.
  `aether://<tag>/content/<rootHash>` resolves to a content target the caller fetches via `IContentService`.
  Registered by `AddCards()`. The cards + resolver surface is covered by **24 tests** — content-hash
  tamper, codec field-binding, signature/version admission, **independent per-owner slots (no lock-out)**,
  two-node carry→resolve-by-URI, and a **squatter that cannot block owner resolution**.
- **Traffic lanes / QoS** (`src/AetherNet.Core/Qos/`). A generic, app-blind `LaneScheduler<T>` orders
  outbound traffic across five lanes (`TrafficClass`: Emergency, Control, Realtime, Standard, Bulk):
  Emergency + Control are a strict must-deliver tier, and Realtime / Standard / Bulk share the rest by
  **weighted deficit round-robin** (default 4 : 2 : 1) — so a bulk download can never starve a real-time
  call, yet bulk still makes guaranteed progress and no lane is head-of-line-blocked. `TrafficClassifier`
  assigns a default lane from a packet's SOS-priority byte + a coarse type category; the class is a
  **local scheduling hint, never written to the wire** (an app-identifying class on the wire would be a
  profiling surface). Covered by 25 tests (strict priority, FIFO-in-lane, real-time not starved by a
  500-deep bulk backlog, bulk still progresses, weighted throughput, oversized packet, classifier
  mapping). The scheduler is the primitive; wiring it in front of the transport send loop is the
  integration step.
- **Privacy hardening — T1 (control-payload encryption) + T2 (ERID exchange composed).**
  - **T1:** a Core-level `IControlPayloadCipher` seam (`src/AetherNet.Core/Privacy/`) — with a Messaging
    `ControlPayloadCipherAdapter` over the Signal envelope cipher — lets `AetherNet.Core` control services
    seal their payloads without depending on the crypto stack. `ProfileService` now seals its PII payload
    (display name / avatar / free-text status) to the recipient inside the Signal session: **no session ⇒
    no send** (never a cleartext fallback), and an unopenable inbound payload is dropped. Closes the
    highest-value cleartext control-payload leak. (The parity fixture is unchanged — it pins the inner
    payload format, which encryption wraps rather than alters.)
  - **T2:** the rotating-ERID machinery shipped **built-but-unconnected** (derivation, announcement codec,
    resolver directory, and the in-session seal were each unit-tested in isolation, but the two halves were
    never wired and the directory never populated). New `EridExchangeCoordinator`
    (`src/AetherNet.Core/Identity/`) + `AddErid()` compose them end-to-end: on an established session a node
    seals its routing key through `IControlPayloadCipher` and announces it (packet 56); an inbound
    announcement is opened and the peer's key recorded in `EridDirectory`, so an established peer can resolve
    the node's rotating wire ERID while an outsider cannot. **Additive and off-wire** — the stable UHID still
    ships until the capability-gated cutover. Covered by an end-to-end integration test (announce → open →
    resolve; inbound via the transport handler; no-session ⇒ no send).
  - **Not in this pass (gated):** the ERID **wire cutover** (swapping the stable UHID for the ERID in the
    packet header changes the byte-pinned wire across all 8 ports; its endpoint needs the two-node RF
    delivery proof); **SOS** coarse-flood / encrypt-to-contacts (a safety tradeoff reserved for explicit
    sign-off); and **MeshTip** payload encryption (money-facing; the tip is relayed + settled hop-by-hop, so
    naive end-to-end encryption breaks the relay/settle flow — it needs a settlement-model change).
- **Relay layer — native circuit-relay cold-start (relay discovery).** The native circuit-relay-v2 transport
  (`CircuitRelayTransportService`) was already complete and tested (reserve → connect → bridge → data, with
  reservation TTLs + per-bridge data/duration budgets), but its routes could only be set by hand
  (`SetRoute` — tests only). New `RelayDiscoveryService` (`src/AetherNet.Core/CircuitRelay/`) + a
  `RelayMessageType.RouteAnnounce` verb close the cold-start: a NAT'd node that has reserved capacity on a
  relay broadcasts *"reach me via relay R (until expiry)"*, and any peer that hears it learns the dest→relay
  route on its own — the decentralised, native "reservation gossip" that `SetRoute` refers to (relay-capable
  nodes are found via the existing `NodeCapabilities.Relay` bit; no external bootstrap). Own / stale /
  non-relay announcements are ignored. The libp2p/IPFS day-1 scaffold (js-libp2p client bootstrap) is a
  separate JS-side/external effort — the C# transport is deliberately the "no-libp2p equivalent."
- **Line-ending hygiene**: added `.editorconfig` + `.gitattributes` rules forcing LF on `.cs` and .NET
  project files (some sources carried malformed double-CR `\r\r\n` endings that inflate line counts and
  cause diff noise). Bulk renormalization of existing files is tracked separately.
- **AetherNetService — Aether becomes a thin client.** The device's identity, its radios and the Signal
  sessions live in **AetherNetService** (`src/AetherNetService`, package `com.bhengubv.aethernetservice`,
  no UI). Aether binds to it over Binder (`BoundNodeClient` → `NodeServiceBinder`, payloads in
  `NodeWire`) and keeps none of its own. Verified on a P30 and a Pixel (Circle OS): chat both ways over
  Wi-Fi, received and confirmed delivered in about 3 s each way; 15 messages each way at once, all 30
  delivered in 7 s. (`97cf0fc`, two-phone test `scripts/e2e-chat.ps1`)
- **Recovery words through AetherNetService** — `GetRecoveryPhraseAsync`, asked only after the phone's own
  fingerprint / PIN / pattern check (`IOwnerCheck`, `AndroidOwnerCheck`). Restore from an app is not built.
  (`dd82c52`)
- **Why a radio can't be used** — each `RadioStatus` carries `Reason` (plain words), `Fixable`, and
  `NeedsPermission`; an older service that sends none of them still decodes. (`8f0d2e8`, `65f17ab`)
- **"Let AetherNet find phones nearby"** — while AetherNet is switched on in Aether's Settings and a radio
  waits on the permission, one line opens AetherNetService's page in the phone's settings
  (`IAetherNetServiceSettings`, `AndroidAetherNetServiceSettings`): the service has no screen to ask from,
  and the phone keeps permissions per app. (`65f17ab`)
- **AetherNetService's permissions, always on show in Aether's Settings** — `NodeLinkStatus.Permissions` lists
  each one the phone keeps for the service (`ServicePermission`: its name as the phone shows it, whether it is
  allowed, and what it is for), and Aether lists them under AetherNet whether or not anything is missing. Each
  opens AetherNetService's page in the phone's settings, the only place a permission can change. The old line
  went away once the radios were allowed, and took the only way to that page with it. An older service that
  lists none still decodes, and Aether falls back to the one line.
- **What keeps AetherNetService running, in Aether's Settings** — a phone short of memory stops even a foreground
  service, and on the P30 nothing started this one again. The list now has "Battery": Aether raises the phone's
  own "let it always run in the background?" prompt for AetherNetService, which only has to declare
  `REQUEST_IGNORE_BATTERY_OPTIMIZATIONS` (the phone does not check which app raises it), so no screen is needed.
  On Huawei and Honor phones it also has "App launch": whether the phone may start AetherNetService again. EMUI 10
  keeps that page for its own apps (it needs a `signature|privileged` permission), so the row opens the phone's
  Battery page, where App launch is the entry to tap, and says so in the phone's words (`ServicePermission.How`).
  The phone does not say how App launch is set, so it shows as not known. New in the contract:
  `ServicePermission.Page`, `.Known` and `.How`, and `IAetherNetServiceSettings.Open(PermissionPage)`. On the P30:
  Battery brings up the phone's "Ignore battery optimizations? Allow the app AetherNetService to stay connected in
  the background?" over Aether, and App launch opens Battery with App launch on it.
- **Aether asks for AetherNetService when the phone does not have it** — Touch My Blood hands over Aether alone,
  and the two are inseparable, so before anything else Aether says what AetherNetService is, where it comes from
  and how big it is, and offers "Download and install". On yes it is found on SleptOn by package name, downloaded,
  checked to be AetherNetService signed with the same key as Aether (a release's hash is not known ahead; the key
  is), and handed to the phone's own installer through an install session, where the person confirms
  (`NodeInstallFlow`, `SleptOnPackageStore`, `AndroidNodePackageVerifier`, `AndroidNodePackageInstaller`). On the
  P30, against a stand-in for SleptOn: the wrong app was refused — "it is com.bhengubv.aethernet, not
  com.bhengubv.aethernetservice" — and never reached the installer; the real one (38 MB) came down in 8 s, passed,
  and the phone's installer opened, first asking to allow installs from Aether. (`904b368`)
- **AetherNetService wears Aether's logo** — built from Aether's own two drawings (`MauiIcon` through
  `UseMauiAssets`); it had no icon, so the phone showed its default puzzle piece. (`cce5dd8`)

### Changed

- **Thirty-two NuGet packages become four.** Nobody chose thirty-two: every project was packable by default,
  so the folder layout silently became the package layout, while a single `VersionPrefix` versioned them in
  lockstep anyway. The only honest lines are the ones a dependency makes a consumer carry, and there were
  three. `AetherNet` is the protocol in one reference; `AetherNet.Node` talks to AetherNetService;
  `AetherNet.WebRtc` and `AetherNet.Sqlite` are separate because each brings weight — SIPSorcery, a native
  SQLite per platform — that nothing else references. **No code moved**: a package can carry many assemblies,
  so the projects are untouched and only the shape on NuGet differs, each bundle naming what it carries and
  depending on `AetherNet` for the rest. The twenty existing per-assembly ids keep moving as **pointer
  packages** — see 3.1.1 — so nobody is stranded and nothing is removed.
- **An app is not a library.** `AetherNetService` was packable and is the Android service APK — marked
  `IsPackable=false`. And `PackageReadmeFile` is named only when the file exists: naming it without one failed
  the entire repo's pack with NU5039, which is why ten projects had never been published at all.
- Aether Aware asks for the phone's own location on Android 13 and up, where the cap had stopped it. The mesh
  does not need it there — which is why its radio permissions keep `neverForLocation` — but "moving with you"
  compares a radio's trail against where this phone has been. Somebody who says no keeps everything else.

- **AetherNetService is a MAUI app**, built the way Aether is — one project, a head for each system — so the service
  and the app that asks it can be the same split on every system, not on Android only. Android head first: same
  package and the same `files/aether-node.key`, so a phone keeps its AetherTag (P30: still `9DMPE-YEWAE` after the
  update, key file untouched, Aether reconnected by itself). It still has no page and no activity; the only component
  another app can reach is still the bind service. The package grows from 37.8 MB to 52.7 MB, MAUI's own libraries.
  At start it now logs whose node it is ("AetherNetService is up as …", and says so when it mints a new identity).
  The node itself is one piece for every head (`NodeCore`); a head adds where the key is kept, its radios, its
  permissions and its pipe.
- **The radio mesh is one piece for every system** (`RadioMesh`, `IRadio`, `TransportRadio`, `InternetRadio` — now in
  `AetherNet.Mesh`); `AndroidRadioMesh` is the phone's radios on top of it, with its foreground service and logcat as
  hooks. A radio that fails with no message (WinRT) is logged with what was thrown and its code.
- **`BoundNodeClient` is in `AetherNetNodeService.Client`**, for every system: it connects through any
  `INodeConnector` and connects again when a connection that is an `INodeConnection` (the binder's, the pipe's) says
  the service went away. Its log goes to an `ILogger` — Aether still sends it to logcat on a phone, Release too.
- **`AetherNet.Node*` is now `AetherNetNodeService*`** — folders, projects and namespaces. (`fff5c7f`)
- **The bound service is `com.bhengubv.aethernet.service`**, declared only by AetherNetService; Aether
  declares no service of its own. (`8bf83d3`)
- **Which contact the radios meet** — `RadioMeeting` points Bluetooth and Wi-Fi Direct at the lowest-sorting
  contact who is actually here (`MeetingHost.Choose`), and re-points them only when that changes, when that
  contact is unreachable, or when a radio becomes usable. It used to re-point them every 30 s at whoever
  sorted lowest, present or not. (`d59df4f`, `65f17ab`)
- **The AetherNet switch is AetherNetService's** — on a phone with AetherNetService, "AetherNet is on / off" in
  Aether's Settings and setup now switches the service's nearby radios for every app on the phone
  (`SetNearbyAsync`, op 11; the state is `NodeLinkStatus.NearbyOn`). Off, only the internet leg runs. The service
  restarts to apply it — a radio once stopped cannot be started again in the same process — and connected apps
  reconnect by themselves. It used to change nothing on such a phone: the service brought its radios up either way.
- **A permission allowed on the phone brings its radio up without a restart** — the phone tells an app
  nothing when that happens, so AetherNetService looks again every 3 s while a permission is missing
  (`PermissionWatch`), brings up the radio it held back, and tells every connected app. It used to stay off
  until the service restarted.
- **Release builds sign with The Geek Network's key** — AetherNetService gains the signing block and Aether
  points at the same keystore. The password is never written down or set machine-wide: Visual Studio's
  Archive signs with the key it manages, and a one-off command line passes it with `-p:`. (`a75a608`, `0c712ea`)
- **The two-phone test leaves other apps and their logs alone** — it no longer clears the phones' logs
  (it reads from each phone's clock at the start), will not start Aether over another app, and checks the
  permission each Android version needs. (`2b52cf0`)

### Fixed

- **Aether Aware never knew where the phone was**, on every Android version since it was written.
  `RequestLocationUpdates` builds a Handler on the calling thread and Aware starts on an ordinary background
  thread, which has no Looper — so it threw every time and the position simply stayed empty. "Moving with you"
  has never had anything to measure against. The overload that takes a Looper fixes it, and the P30 now
  reports metres walked where it always read zero.
- **The setup wizard told a Pixel it was not a phone.** Since the service split the app runs no radios of its
  own, and it was still asking itself — so the radios step read "radios only exist on a phone" on a phone with
  both, never offered the permission its radios were waiting for, and Aware stayed silent on every Android 12+
  device. A whole feature dead, with one odd sentence as the only symptom. `NodeRadioSetup` asks the node
  instead; a service that has not answered yet reports nothing rather than "no radios".
- **Aware heard no Wi-Fi access points** on a phone that listed four to itself. A phone hands over the access
  points around you only to an app that may use your location, and a service with no screen is always in the
  background — and the refusal arrives as an **empty list**, not an error, so it never even reached the catch.
- **A foreground service with no screen was refused location outright** from Android 12.
  `AetherLinkService` now declares itself a location service as well as a connected-device one, and claims
  that kind only when location is actually allowed: claiming it without the permission throws from Android 14
  and takes the mesh link down with it. It falls back to connected-device alone if the phone refuses at all.
- **Quiet help's screen rendered unstyled.** A page's `<style>` belongs to that page and goes with it on
  navigation; two other pages each carried their own copy of the card rules and Quiet help carried none, so
  its title, explanation and button label ran together in one grey paragraph — on the screen somebody reaches
  when they are in trouble. The shared rules live in the stylesheet now. Every markup test passed throughout,
  because a markup test never loads CSS.
- **Silent failures, swept.** Three whole features were dead behind a `LogDebug`, each reporting a perfectly
  plausible zero: 2,695 adverts arriving while the phone said it heard nothing, a position that threw on every
  Android there has ever been, and an empty access-point list. A silent zero cannot be told apart from a quiet
  room. The tree was audited — 89 catches logging an exception at Debug, 84 empty ones — and the ones whose
  failure is total, invisible, and reported as a plausible value now **count**: the first is said plainly, then
  every Nth, with a running total. That includes the thirteen "malformed payload — dropped" sites, where each
  kind of packet counts apart, so the one that has gone deaf is named rather than lost among the rest. The fix
  was never a louder log level — it was that nothing counted.

- **The Wi-Fi radio used the first network up, not the one the device is on.** On a computer with a Hyper-V switch
  (172.23.x) and an unplugged cable that had given itself an address (169.254.x), it swept the wrong network for the
  phone and listened for it on the wrong one, and never found it. It now prefers a network with a gateway, never takes a
  self-given address, puts virtual adapters last, and sends and listens for its multicast on that network. A phone with
  one Wi-Fi — or one that keeps its routing table from apps, as Android does — gets what it always got.

- **Aether could not see AetherNetService on Android 11+** — package visibility; Aether now declares it in
  `<queries>`. (`ac18976`)
- **A Wi-Fi link that came back was never announced** after the first peer, so held messages waited
  forever. (`f34090e`)
- **The Wi-Fi link dropped once a minute** — anything that connected to the meeting port and hung up (an
  adb port scan on the dev PC) tore the meeting down with the working link in it; anyone on the same Wi-Fi
  could. Callers that do not say who they are are now turned away and logged. Two sends at once could also
  interleave their frames, and a frame the far side would refuse ended the link. (`d59df4f`)
- **An open Aether could not reach AetherNetService after the service was updated** — a bind left
  unanswered (`OnBindingDied` / `OnNullBinding` unhandled, no timeout) held every call; one failed retry
  was the last; and a restarted service was never told whom to meet. Now: 20 s limits, retries backing off
  to 30 s, subscriptions and contacts carried to every new connection. Verified on both phones. (`8d976c0`)
- **AetherNetService crashed on some cold starts on Android 16** — a segmentation fault when Bluetooth
  opened a GATT server with no permission. Every radio now checks its permission before touching its stack
  (`RadioPermissions`). Not yet re-run on the phone. (`16e9544`)
- **Aether never recovered from a service that died as it started** — the tag lookup cached its first
  failure for good, dead-service calls surfaced as `DeadObjectException`, and a death notice arriving during
  a retry was dropped. Not yet re-run on the phone. (`6e2255d`)

### Security

- **SIPSorcery 10.0.10 → 10.0.17.** Two high-severity advisories, both fixed in 10.0.14: denial of service via
  an out-of-bounds read parsing an SCTP SACK chunk (GHSA-jwjp-4649-v8jp), and a malformed UDP datagram killing
  the TURN receive loop with no restart (GHSA-pfvm-w89x-94jw). This is the WebRTC transport, whose whole job is
  taking packets from strangers.
- **SQLitePCLRaw 2.1.11 → 3.0.5**, with **Microsoft.Data.Sqlite 9.0.0 → 10.0.12** — answering CVE-2025-6965 /
  GHSA-2m69-gcr7-jv3q at last. The suppression recorded against it was correct when written: no patched bundle
  existed, the bug needs attacker-controlled SQL to reach, and it was tracked to bump the moment one shipped.
  One has. The app shipped the vulnerable native too, and is bumped with it.
- **AngleSharp 1.8.3**, named directly over bUnit's transitive 1.2.0 (mXSS, fixed in 1.5.0) — a test project
  is the one place a DOM parser is genuinely asked to parse markup. And **SourceLink 8.0.0 → 10.0.401**.
- **Every `NuGetAuditSuppress` in the tree is gone**, and the solution audits clean without them. Four were
  stale — for the advisory already answered — and between them they were shadowing two live ones that had
  never been seen. The way through was to delete them all and let the audit speak, rather than reason about
  which were still earned. A suppression that outlives its advisory is a place a real warning goes to die.

### Documentation

- Brought `docs/PROTOCOL_SPEC.md` §2.5 (Packet Types) current — the table had stopped at `34`; added
  the already-shipped `35–43` and `50–57` types it was missing.
- Brought `docs/aether-node-service.md` current: status, the contract (`MeetAsync`, why a radio can't be
  used), staying connected, the Android mapping (component, `<queries>`, where the radios' permission is
  granted), the open-admission grant stance, and an honest §9 of what is built, verified and open.

## [3.0.0] — 2026-07-18

**BitTorrent + mesh content distribution — a category expansion for AetherNet.** An AetherNet node can
now join any public BitTorrent swarm and pull files from the world's largest peer-to-peer network, and
a **gateway** re-seeds that content into the offline mesh as encrypted chunks — so peers with **no
internet at all** still receive it, carried by a new **segmented, resumable downloader** engineered for
unreliable, high-churn multi-peer links. Together these move AetherNet from an offline messenger to an
offline-capable **content-distribution network**. **This is a milestone MAJOR, not a wire break:**
BitTorrent runs on its own framing (TCP/µTP), deliberately **off** the AetherNet mesh wire; the
downloader additions are additive; **no existing packet type, serialization, or fixture changed** — a
node on 2.5.0 and a node on 3.0.0 speak the identical mesh protocol. **Fully backward-compatible.** See
[VERSIONING.md](VERSIONING.md) for the milestone-major rule.

### Added

- **Real, interoperable BitTorrent (C# reference).** A from-scratch BitTorrent implementation in two
  new projects (`src/AetherNet.BitTorrent`, `src/AetherNet.BitTorrent.Gateway`): bencode,
  `.torrent`/magnet + SHA-1 info-hash, BEP-3 peer-wire with rarest-first selection over real TCP,
  HTTP (BEP-3/23) + UDP (BEP-15) trackers, Mainline DHT (BEP-5) + PEX (BEP-11) + ut_metadata
  (BEP-9/10), µTP (BEP-29), and BitTorrent v2 SHA-256 merkle (BEP-52). A **gateway**
  (`TorrentMeshGateway`) bridges torrent pieces ↔ AetherNet content chunks so an offline mesh peer can
  receive a file pulled from a public swarm. **Interop proof:** the independent MonoTorrent library
  computes the identical info-hash for a torrent we build. Kept deliberately **off** the AetherNet
  mesh wire (real BT framing over TCP/µTP) — no existing packet type, serialization, or fixture
  changed. 125 tests.
- **Segmented, resumable content downloader.** `SegmentedContentDownloader` in
  `src/AetherNet.Content/Download/` adds concurrent segmented fetch, dynamic re-split of the slow
  segment, an adaptive-parallelism controller, direct-to-offset writes into a preallocated stream (no
  whole-file buffer or merge step), active resume from `IContentStore`, transient-vs-permanent retry,
  and a single error boundary — over an `IChunkSource` seam (`MeshChunkSource` wires it to the live
  `IContentService`). Adds `ContentService.AssembleToAsync(rootHash, Stream)` (streaming; additive,
  non-breaking). 11 tests.
- **BitTorrent ported to all 8 language SDKs, byte-identical.** The BitTorrent codec + logic core now
  ships in C#, Go, Python, TypeScript, Kotlin, Swift, and C, each pinned to a shared fixture corpus
  (`fixtures/bittorrent/vectors.json`, 27 vectors across 7 categories: bencode, info-hash, peer-wire,
  µTP, merkle, compact-info, KRPC). Every SDK's fixture test asserts byte-identity against the
  Go-oracle + MonoTorrent-validated C# reference.

### Documentation

- **README reconciled to reality; BitTorrent surfaced; all 20 translations re-synced.** Added a
  plain-language **"In plain words"** summary at the top of the README; corrected the "…in CI" wording
  throughout to the actual enforcement mechanism — a shared cross-language fixture corpus that every
  implementation must match (the GitHub Actions workflow files exist, but every commit ships
  `[skip ci]`, so the corpus is run locally per language); added a **BitTorrent** column to the
  Implementations table (C# = full client ✅, the other seven = wire-formats-only ◐) with a legend;
  and fixed the human-language count (11 → 20). All 20 `docs/i18n/*/README.md` translations were
  re-synced to match. **No code, wire format, or fixture changed.**
- **Working in-page anchors in translated READMEs.** Added explicit `<a name>` anchors to the
  "What you get" and BitTorrent section headings across English + all 20 translations and repointed
  every internal cross-reference at them, so the links resolve regardless of the (translated) heading
  text. The two "What you get" cross-references — previously bold plain text in the translations — are
  now clickable in every language.

## [2.5.0] — 2026-07-05

**Browser WebRTC (Go + TypeScript) + portable relay + Rust transports on-by-default.** The WebRTC
data-channel transport now runs in the **browser** (TypeScript over the native `RTCPeerConnection`,
Go via `js/wasm`), the HTTP/QUIC relay moves into the portable core so macOS/Linux desktop nodes can
use it, and the Rust `webrtc`/`lora` transports ship on by default. **No mesh wire-serialization or
fixture byte changed** (`git diff fixtures/` empty).

### Added

- **TypeScript browser build** — the WebRTC transport runs in the browser over the browser's **native
  `RTCPeerConnection`**. A new `PeerLink` backend seam splits the WebRTC backend into
  `peer-link.werift.ts` (Node) and `peer-link.dom.ts` (browser, native DOM API); `WebRtcTransport` is
  now backend-agnostic. New `"browser"` export condition → `dist/browser/index.js` (esbuild), with
  `build:browser` / `typecheck:browser` scripts and a `src/browser.ts` entry. Verified: two in-page
  nodes negotiate a real `RTCDataChannel` and exchange bytes in a browser; the Node/werift path is
  unchanged (loopback 2/2, tsc green).
- **Go `js/wasm` browser transport** — `go/cmd/wasmdemo` builds the WebRTC transport to WebAssembly
  and runs it in the browser via pion's `js/wasm` binding to the native `RTCPeerConnection`
  (a `!js||!wasm` stub keeps `go build ./...` green). Verified: real-browser `RTCDataChannel`
  loopback PASS.
- **Portable HTTP/QUIC relay** — `HttpRelayTransportService` / `QuicRelayTransportService` moved out
  of the Windows-only `AetherNet.Transport.Windows` package into the **portable** `AetherNet.Transport`
  package, so macOS/Linux desktop nodes get the Aether Purple relay fallback. New
  `AddHttpRelay(baseUrl, localNodeId)` / `AddQuicRelay(baseUrl, localNodeId)` DI extensions; the
  RF-test sample is now portable (`net10.0`). Verified: relay round-trip PASS as a net10.0 program.
- **Rust transports on by default** — the `webrtc` (webrtc-rs) and `lora` (serialport) Cargo features
  are now in `default`, so `cargo build` / `cargo test` compile and run them without `--features`.
  Availability stays a runtime decision the app owns. Verified: `cargo test` green (51 binaries, 0
  failed).

### Changed

- **(Breaking for direct relay-type consumers)** the C# relay transports moved package + namespace:
  `AetherNet.Transport.Windows.Services.{Http,Quic}RelayTransportService` →
  `AetherNet.Transport.Relay.*` (in the portable `AetherNet.Transport` package). **Migration:** if you
  referenced these types directly, change the `using` / package reference to `AetherNet.Transport`.
  The common `AddWindowsTransports(httpRelayBaseUrl: …)` DI path is unchanged and still wires the relay
  (verified).

### In progress (not in this release)

- Full platform coverage is being built out and is **not** claimed here: the C and Swift
  `AETHERNET_WITH_WEBRTC` build-gate flips, Android (`org.webrtc` + native radios), iOS (on-device
  WebRTC + CoreBluetooth/CoreNFC), the Rust `wasm32` browser path, the TypeScript fetch-relay + Web
  Bluetooth/NFC, and a transport×platform build-and-run coverage gate. This release ships only the
  browser (Go + TS) and desktop pieces that are built and verified.

### Tests

- Verified per changed language on Windows: Rust `cargo test` (51 binaries, 0 failed); Go
  `go test ./...` (all `ok`); C# `dotnet test` on the solution (~1363 tests, 0 failed — Core 1203,
  Transport.WebRtc 17, +Market/Vault/Forge/Space/Fmhy/Soak/InteropTest); TypeScript node `tsc` +
  werift loopback (2/2) + browser `tsc` + a real-browser data-channel loopback (PASS). Wire fixtures
  unchanged; Python / Kotlin / Swift / C source unchanged by this release.

## [2.4.1] — 2026-07-04

**Signalling-fixture pin + doc-honesty follow-ups.** A skeptical audit after the 2.4.0
serverless-integration closure found four loose ends; all four are closed here. **No mesh
wire-serialization or fixture byte changed** — the new shared signalling fixture equals the exact
bytes all 8 languages already produced.

### Added

- **Shared WebRTC signalling fixture** (`fixtures/webrtc/`) — the SDP/ICE `AWS1`+JSON handshake frame
  is now pinned by ONE cross-language byte corpus (`inputs.json` + generated `expected/*.bin`),
  mirroring `fixtures/circuit-relay/`, generated by the new Go oracle `go/cmd/webrtcfixturegen`. Five
  canonical cases cover offer/answer/candidate plus the tricky vectors: base64 `+`, `< > &` →
  uppercase `\uXXXX`, non-ASCII (`ç é 世`) → `\uXXXX`, and `SdpMLineIndex` 0 and 3. **All 8 SDKs'
  signalling tests now READ this shared fixture and byte-compare** — the per-language hardcoded
  golden literals are gone, so editing the fixture fails all 8. C# gained an internal byte-neutral
  `Frame`/`Deframe`; Go gained exported `FrameSignal`/`DeframeSignal` (the bytes `SendSignal` sends
  are unchanged).

### Fixed

- **Stale "Go diverges" comments** — the TypeScript carrier doc-comment claimed the Go carrier uses
  `encoding/json` and diverges on `+ < > &`; untrue since 2.4.0 (Go hand-rolls the STJ-exact
  escaping). Corrected the TS comment and reframed the Rust one so no comment implies any SDK's
  signalling frame diverges — all 8 match the C# reference byte-for-byte.
- **Stale fixture count in the design docs** — `docs/index.md`, `docs/PROTOCOL_SPEC.md`,
  `docs/THREAT_MODEL.md` and their 10 translated `PROTOCOL_SPEC`/`THREAT_MODEL` said "10
  …fixtures/cases"; corrected to **17** wire-format fixtures (matching disk and the READMEs). The
  stale, unverifiable "122 assertions" count was dropped for a qualitative statement, and
  `OPEN_ISSUES.md`'s "14 fixtures / 4 Signal vectors" corrected to 17 / 6.

### Tests

- `TEST_RUN_2.4.1.md` records a real per-language run: the signalling fixture + kept suites pass in
  all 8 languages (Go/TypeScript/Python/C#/Kotlin/Rust on Windows; Swift + C on the macOS build
  server). Out of scope and unchanged: the aiortc real-peer WebRTC P2P byte-exchange tests
  (`test_transport_webrtc.py`), which need a live network path.

## [2.4.0] — 2026-07-04

**Serverless-integration gap closure.** Five cross-language gaps closed at full function
with byte-identical wire parity preserved (no mesh wire-serialization or fixture changed).
Verified per language; Swift and C on the macOS build server.

### Added

- **Transport-backed WebRTC signalling carrier** (`RelayWebRtcSignaling`) — carries the WebRTC
  SDP/ICE offer/answer handshake **out-of-band over any transport** (the circuit relay, the mesh,
  or an in-process channel), so two nodes negotiate a direct data channel with **no central
  signalling server**. Framed with a 4-byte `AWS1` magic + JSON body — out-of-band, so it changes
  no mesh wire-serialization and no fixture. Shipped in all 8 WebRTC-capable SDKs; full headless
  offer→answer→direct-data handshake verified in Go, TypeScript, and Rust; carrier round-trip +
  byte-parity elsewhere.
- **Circuit-relay-v2 auto-selected as a serverless fallback transport** — the native
  `CircuitRelayControl` (PacketType **57**) relay engine is now wrapped as a transport and
  registered with the `TransportManager` at last-resort power cost, so a node with no direct path
  to a peer transparently routes through a third node that can reach both — decentralised, no
  libp2p, no server. Shipped in all 8 SDKs; wire messages are the byte-identical `RelayFrame`
  corpus under `fixtures/circuit-relay/`.

### Security

- **Fail-closed route-reply (RREP) verification** (all 8 SDKs) — AODV-style routing no longer
  installs a forward route from an unverified RREP. The default verifier now **REJECTS** every
  route reply (an absent or partial verifier is fail-closed), and a real `Ed25519RouteReplyVerifier`
  accepts only an RREP carrying a valid Ed25519 signature from the node it claims to originate from
  (checked over the shared canonical signable bytes). Closes the RREP-hijack / blackhole hole. **C**
  previously performed *no* RREP verification at all and now ships a fail-closed verify hook. No
  wire-format change — the packet signature field already existed and the signable-data layout is
  reused unchanged.

### Fixed

- **TypeScript packet-signing determinism** — the canonical signable-bytes builder used
  `Buffer.allocUnsafe` + a `DataView` over Node's shared buffer pool, writing to the pool offset
  instead of the buffer and producing non-deterministic signable bytes (Ed25519 verification failed
  intermittently under load). Fixed to `Buffer.alloc` + offset-correct writes. **Byte layout
  unchanged** (same fields, widths, little-endian order); the cross-language fixture corpus is
  unaffected.
- **C `aether-tests` aggregate** — `test-circuit-relay-fixture` (the circuit-relay byte-parity test)
  was registered but omitted from the aggregate build target, so a fresh/CI build never compiled its
  binary. Added to the aggregate `DEPENDS`; verified on the macOS build server.
- **Signalling frames are now byte-identical across all 8 languages.** The transport-backed WebRTC
  carrier's `AWS1`+JSON control body is now escaped exactly like C#'s `System.Text.Json`
  `JavaScriptEncoder.Default` in every SDK — the seven bytes `+`, `<`, `>`, `&`, `'`, `"` and
  backtick, plus every non-ASCII scalar as an uppercase `\uXXXX` per UTF-16 code unit (astral
  scalars as a surrogate pair). Go, Rust, C, Kotlin, and Swift previously used their stdlib JSON
  encoder and produced a divergent frame whenever an SDP/ICE value carried one of those bytes
  (e.g. a base64 `+` in an ice-pwd, or a non-ASCII `a=ice-ufrag`); C#, Python, and TypeScript were
  already exact. The **C** carrier additionally gained an `sdp_mline_index` field so a candidate
  frame carries the real m-line index rather than a hardcoded `0`. These are out-of-band control
  frames — no mesh wire-serialization and no fixture changed.
- **C build on CMake 4.x** — the vendored cJSON dependency was pulled with `FetchContent_MakeAvailable`,
  which runs cJSON's bundled CMakeLists; that file's ancient `cmake_minimum_required` is rejected by
  CMake 4.0+, breaking `cmake` configure on current toolchains. cJSON (a single source file) is now
  compiled directly via `FetchContent_Populate` — the same source-only pattern already used for BLAKE3
  and micro-ecc — so a plain `cmake ..` configures and builds clean (full `ctest` 60/60).

### Documentation

- Documented the circuit-relay-v2 engine (PacketType 57) and its `fixtures/circuit-relay/` corpus.
- Corrected the WebRTC-transport comments across all 8 SDKs (and both WebRTC READMEs) to the
  **serverless-by-default** design — host-candidate-only ICE, STUN/TURN optional for NAT traversal.
- Marked the one-time-prekey-pool and C Signal-Protocol notes **resolved** in `docs/THREAT_MODEL.md`,
  `docs/index.md`, and `docs/PROTOCOL_SPEC.md` after verifying a default-100 OPK pool and a full
  X3DH + Double Ratchet C implementation in all 8 languages.
- Corrected the README cross-language fixture counts (**17** wire-format fixtures, **6** Signal test
  vectors); fixed the `CONTRIBUTING.md` repo URL and aligned its contribution posture with the README.
  (Translated docs under `docs/i18n/**` carry the same stale ICE/OPK/C-Signal wording and are a
  tracked follow-up.)

---

## [2.3.0] — 2026-07-03

**Security & privacy layer.** A recovery-phrase backup, Bluetooth
tracking-protection, panic-wipe, and decentralised multi-device sync — each implemented in all
eight languages and pinned to a shared cross-language fixture. Additive; **no wire-format change to
existing packets**. These sit *alongside* the 18-service wire suite, not inside it: three are
**local** (no new packet type), and multi-device sync carries its own envelopes inside the existing
DTN/mesh path. Swift and C additionally verified on the macOS build server.

### Added

- **Recovery-phrase backup** (`AetherNet.Security.Backup`) — standard **BIP-39** encoding of the
  32-byte Ed25519 identity seed as a **24-word** phrase, SHA-256-checksummed (a mistyped word is
  rejected, never silently wrong), verified against the official Trezor test vectors. Restore a node
  from the words alone — no server, no custodian. `fixtures/bip39/`.
- **Bluetooth tracking-protection** (`AetherNet.Security.Privacy.BlePrivacy`) — rotating, key-derived
  BLE Service UUID (HMAC-SHA256, 15-minute window) + IRK-based resolvable private addresses (the RFC
  `ah` function, AES-128) to defeat passive BLE device-tracking. `fixtures/bleprivacy/`.
- **Panic-wipe** (`AetherNet.Security.Privacy.PanicWipe`) — duress-PIN (SHA-256, constant-time
  compared) triggered secure-erase of all identity key material (overwrite-with-random, then zero),
  over a fixed manifest of identity key names. `fixtures/panicwipe/`.
- **Multi-device sync** (`AetherNet.Security.Sync`) — decentralised, server-less device-linking: an
  Ed25519-signed `DeviceLink` pairs a user's own devices, and last-write-wins `SyncRecord` binary
  envelopes reconcile state, carried E2E-encrypted over DTN/mesh — no cloud account, no sync server.
  `fixtures/sync/`.

### Notes

- The `DeviceLink` Ed25519 signature is **byte-identical across 7 of the 8 languages**. Apple's
  CryptoKit deliberately randomises Ed25519 signatures, so Swift reaches **verification** parity (a
  valid, byte-differing signature) — the signed body stays byte-identical and every link cross-verifies
  on all 8 SDKs. It is the only place in this layer where "byte-identical" carries an asterisk.
- New wire formats (`SyncRecord`, `DeviceLink`, the BLE rotating-UUID + RPA scheme) are specified in
  `docs/PROTOCOL_SPEC.md` §12; threat model in `docs/THREAT_MODEL.md`.

---

## [2.2.0] — 2026-07-02

**The full wire-service suite — every reserved packet type is now a real, byte-identical
service in all eight languages.** Additive; no wire-format change to existing packets. Closes the
"reserved-but-unserviced PacketType" gap surfaced by a two-pass protocol audit: 18 packet types
that the wire format had reserved but no SDK actually produced or handled now have thin,
fixture-locked services (produce + handle + event) across C#, Go, Python, TypeScript, Kotlin,
Rust, Swift, and C. Swift and C additionally verified on the macOS build server.

### Added

- **Presence** — beacon (PacketType 21) + query (22) over a rotating, key-derived ephemeral
  routing ID plus a coarse geohash (never the stable identity). `fixtures/presence/`.
- **Heartbeat** — lightweight peer-liveness keep-alive (10). `fixtures/heartbeat/`.
- **Profile sync** — signed profile-card exchange over the mesh (23). `fixtures/profiles/`.
- **Ephemeral-routing-ID announce** — directed transport of an encrypted ERID announcement so a
  friend can still reach you after your routing ID rotates (56). `fixtures/erid/`.
- **Pre-key exchange** — request (25) + response (26) transport of a Signal pre-key bundle over
  the mesh, to bootstrap an end-to-end session with an unmet peer. `fixtures/prekey/`.
- **Channels** — signed messages to a private, members-only group channel (7). `fixtures/channels/`.
- **Push-to-talk** (15) + **screen share** (32) — binary media frames sharing the 29-byte
  VoiceCall/VideoFrame header (call_id big-endian, sequence/timestamp little-endian, flag byte).
  `fixtures/media/`.
- **Call control** — ring / accept / decline / hang-up signalling for voice and video (27).
  `fixtures/videocall/`.
- **SOS acknowledgement** — delivery confirmation back to the sender of an emergency broadcast
  (6). `fixtures/sos/`.
- **Space breadcrumbs** (40), **Forge announce** (41), **Vault shard request** (42) — the wire
  bindings that let the existing Space / Forge / Vault modules produce and handle their mesh
  packets. `fixtures/space/`, `fixtures/forge/`, `fixtures/vaultshard/`.
- **Bandwidth measurement (ABMF)** — probe (53) / ack (54) / gossip (55) binary link-throughput
  wire binding, little-endian, `expected_hex`-pinned. `fixtures/bandwidth/`.
- **Documentation & discoverability.** README rewritten around a "What you get — every service,
  in every language" capability table (all 18 services with packet numbers, fixture paths, and
  8/8 language coverage), a byte-identity headline, a definitional lede, and an 8-question FAQ.
  Human-language translations expanded from 11 to **21** — added isiZulu, Afrikaans, Sesotho,
  Kiswahili, Hausa, Amharic, Hindi, Indonesian, Bengali, and Urdu under `docs/i18n/`, and fixed
  the per-file language-selector bar so cross-language navigation resolves from every page. Added
  `llms.txt`, a `robots.txt` AI-crawler allowlist, and `CITATION.cff` for search/LLM discoverability.

### Notes

- Each service is a thin binding — it produces and handles its wire packet and raises events; the
  host application wires it to its Signal session, routing table, and local state. This is the
  protocol layer, on the same honest RF footing as the rest of the SDK (radio paths remain
  field-unverified until the hardware bring-up tracked in `OPEN_ISSUES.md`).

---

## [2.1.0] — 2026-07-01

**libp2p PeerID identity bridge + decentralised relay layer (spikes).** Non-breaking; no
wire-format change. Adds the identity handoff that lets an AetherNet node compute its own and
any peer's libp2p PeerID from the Ed25519 public key alone — the bridge to the global libp2p
relay / DHT — at full eight-language parity.

### Added

- **`Ed25519 public key → libp2p PeerID` derivation at full eight-language parity** (C#, Go,
  Python, TypeScript, Kotlin, C, Rust, Swift). Pure and deterministic —
  `identity-multihash(protobuf(Ed25519, pubkey))` → base58btc, no multibase prefix — byte-identical
  across languages and verified against real `js-libp2p` output. New `fixtures/peerid/` cross-language
  corpus + Go oracle (`go/cmd/peeridfixturegen`). The C# surface is `AetherNet.Identity.PeerId`
  (in `AetherNet.Core`).
- **Decentralised relay layer** under `relay/` — feasibility-verified libp2p spikes with green
  tests: circuit-relay-v2 reservation + relayed connect, DCUtR hole-punch, SFrame-over-WebRTC
  blind forward (byte-exact), a .NET↔js-libp2p host, and an in-browser (WebView) libp2p boot.
  In-repo substrate research for riding existing global libp2p networks before AetherNet has its
  own node fabric; additive, and not shipped in the SDK packages.

---

## [2.0.0] — 2026-06-26

**Breaking wire-format release.** The delay-tolerant networking (DTN) bundle
envelope moves from JSON to a canonical **binary** wire format, byte-identical
across all eight language implementations. A 2.0.0 node and a 1.x node can no
longer exchange DTN bundles — hence the major bump, per the wire-break rule in
[VERSIONING.md](VERSIONING.md). The cross-language fixture corpus
(`fixtures/dtn/`) pins the exact bytes and `fixture-interop.yml` gates them.

### Changed — BREAKING

- **DTN bundle wire format: JSON → binary envelope.** One canonical little-endian
  envelope for `DtnBundle` (PacketType 18), `CustodyAck` (19) and
  `DeliveryReceipt` (20), with a `format_version` byte for future migration.
  Replaces the JSON serialisation that had silently diverged across languages
  (base64-vs-int-array payloads, ISO-vs-millisecond timestamps,
  dashed-uuid-vs-hex ids). Pinned by `fixtures/dtn/expected/*.bin` generated from
  the Go oracle. Clean break — there is no dual JSON/binary read path.
- **C SDK: real DTN store-and-forward + epidemic replication.** The C node now
  accepts custody of third-party bundles — holds, acks and relays them (it
  previously dropped them) — reaching custody parity with the other SDKs.

### Added

- **Phase-2 application modules at full eight-language parity**, each with
  cross-language behavioural tests: **Vault** (Reed-Solomon erasure-coded
  backup), **Forge** (mesh package cache), **Space** (geo-pinned breadcrumb
  noticeboards), **Market** (P2P marketplace + Proof-of-Vicinity escrow) and
  **FMHY** (markdown content catalogue + parser).
- **Real P-256 ECDSA signature-verify fallback** across all eight SDKs,
  fixture-verified (PROTOCOL_SPEC §7.5). C vendors micro-ecc; the others use
  their platform crypto.
- **WebRTC P2P internet transport** (`AetherNet.Transport.WebRtc`) across all
  eight languages — a serverless data channel (DTLS-SRTP) with SDP/ICE carried
  over an injected signalling channel, loopback-verified. This is the first real
  (non-simulated) transport the cross-language ports can carry; it does not
  change the mesh wire format. (Swift builds; its runtime test is gated in CI by
  the `libdatachannel` system dependency.)
- **Real LoRa serial transport** driver across all eight languages (previously a
  stub everywhere).
- **Real NFC and NearLink transports** on Windows (BLE-GATT central with an RSSI
  proximity gate) and Android (HCE / SSAP-over-BLE-GATT service).

### Fixed

- Replaced a cluster of build-and-drop / fire-once stubs with real behaviour:
  the C voice, group-voice and streaming paths now serialise and transmit on
  send; Rust surfaces inbound voice, group-voice, media segments and video
  frames; the C# `NullGroupKeyProvider` emits the documented warning instead of
  silently sending plaintext; the C and Python anomaly detectors use a real
  windowed geohash rate-limit (was fire-once-per-node-forever); the Wi-Fi Direct
  Group-Owner reply path is now bidirectional; Rust bandwidth surfaces
  locally-probed transports before the first gossip.
- A systemic **stub-guard** test now fails the build on any new stub marker.
- Test-suite hardening: the Python `_run` helpers use a persistent per-module
  event loop (kills cross-file pollution — 130 bulk failures → 0; suite now
  745 pass / 1 skip), and the Rust DTN integration tests were migrated to the
  binary envelope.
- **WebRTC native transport bring-up.** The opt-in native loopbacks (Swift via
  `libdatachannel`, Kotlin via `webrtc-java`) are now proven end-to-end, which
  surfaced and fixed two real defects: a Swift use-after-free in `WebRtcPeerLink`
  teardown (a callback could fire into a freed peer — user-pointers are now
  retained and teardown is deferred and idempotent) and a Kotlin crash on
  headless mesh nodes (`webrtc-java` aborted bringing up audio hardware; it now
  uses a dummy `AudioDeviceModule`).
- De-flaked two timing-sensitive tests (Rust pre-key-rotation persistence, C#
  bandwidth confidence-advance), made the Swift test suite strict-concurrency
  clean, and raised the Rust MSRV to 1.88.

### Security

- **C SDK HMAC-SHA256 key-length fix.** `aethernet_hmac_sha256` now uses the
  streaming libsodium HMAC API (`crypto_auth_hmacsha256_init/update/final`). The
  one-shot `crypto_auth_hmacsha256` it previously called reads a *fixed* 32-byte
  key and ignores the supplied key length — an out-of-bounds read for keys
  shorter than 32 bytes. No in-tree AetherNet call site passed a short key, but
  the helper is public API.

### Tests

- Cross-language test coverage was re-verified by reading every SDK's tests directly
  (an earlier automated audit had wrongly flagged many thorough suites as shallow).
  The three real gaps it surfaced are now filled with behavioural tests: Go's
  in-memory + filesystem key-value stores (round-trip, durability across instances,
  namespacing, input validation), Rust's single-node `InMemoryPoVService`
  (issue/verify/accept/score, tampered-token + self-vouch rejection, defection
  penalty), and Kotlin's `MeshTipService` send/receive (broadcast vs routed unicast,
  settlement, relay-onward, drop paths). All other reported gaps were already covered.

### Dependencies

- Dependabot bumps across Rust, .NET, npm, Go and Kotlin.

---

## [1.8.0] — 2026-06-14

**Money layer + real Vault/PoV + 9-language parity.** A generic mesh-level
incentive surface so any application can settle a tip on top of an
established AetherNet relationship without each app inventing its own
billing protocol — plus the cryptography we promised the threat model.

### Added — `AetherNet.Tipping`

New package shipping the generic `TipPacket(24)` send/receive primitives.
A node now exposes a `SettleMeshTipAsync` provider hook; routers settle a
tip across any path the sender can already reach. Tipping is wire-level —
it does not depend on any single currency layer, including `Sdpkt`.

### Added — `PoVTokenExchange(43)` packet

Pairs with the existing Proof-of-Vault / Proof-of-Velocity stack so the
network can verify a tip is backed by actual stake without a centralised
oracle. Default interface method on the relationship provider — existing
implementations compile unchanged.

### Changed — Vault: stub → real Cauchy–Reed–Solomon

`AetherNet.Security.Vault` replaces the previous placeholder with a
production Cauchy-Reed-Solomon implementation. Wire format unchanged;
shard sizes and parity ratios fixed at the values exposed in 1.6.x. The
codec is implemented once and shared across all 9 SDKs.

### Changed — PoV: stub → real Ed25519

`AetherNet.Security.Pov` replaces the placeholder verifier with real
Ed25519. Mirrors the canonical RustCrypto reference; conformance fixtures
in `tests/cross-language/` lock the byte-for-byte outputs across every SDK.

### Added — 9-language parity (ArkTS / HarmonyOS joins as the 9th SDK)

Cross-language parity proven byte-identical on the new tipping +
Vault + PoV surface across **C#**, **Go**, **Python**, **TypeScript**,
**Kotlin**, **Rust**, **C**, **Swift**, and **ArkTS (HarmonyOS)**. The
Swift build is Mac-gated as before; the ArkTS port ships from a
Windows-side `npx tsx` test harness with the same fixture corpus.

### Compatibility

Non-breaking. `SettleMeshTipAsync` and `PoVTokenExchange` are default
interface methods — existing `IAetherNetRelationship` implementations
compile and run unchanged.

---

## [1.7.0] — 2026-06-13

**ERID — the Ephemeral Routing Id privacy primitive.** Closes the
single largest metadata-leak surface the 1.6 threat-model audit flagged:
a node's wire address no longer doubles as a long-term identifier. Pairs
with eight cross-cutting privacy + anti-spoofing fixes that landed
alongside.

### Added — `EphemeralRoutingId` (the T2 primitive)

A rotating, key-derived wire address. The address itself is a function
of `(identity, epoch)`; everyone who already knows the identity can
derive the current ERID, anyone who doesn't sees an opaque rotating
string. Implemented in `AetherNet.Core` and `AetherNet.Security`.

### Added — `EridDirectory`

Resolves the rotating wire address inside an established relationship.
Replaces the prior long-term routing table for in-relationship lookups.
The directory salts entries so the on-the-wire reputation gossip never
exposes the underlying UHID.

### Added — `EridAnnounce` packet type `(56)`

The handshake frame for advertising the current ERID to an already-
authenticated peer. Capability-gated (see below) so unupgraded nodes
silently fall back to the legacy routing.

### Added — `EridAnnouncementCodec`

The canonical wire codec for the ERID handshake. Identical byte output
across all 8 SDKs, proven via `tests/cross-language/erid-fixtures.json`.

### Added — `EridExchangeService`

Stage-1d in-session ERID exchange. Two peers that already share a
Signal-derived identity rotate their wire addresses without
re-handshaking the application layer.

### Added — `erid-routing` capability gate

The capability is declared but **not yet advertised by default** in
1.7.0; this is the upgrade-window window for downstream apps to adopt
the new primitive before nodes start filtering on it.

### Changed — Privacy hardening across the wire

- Salt directory names on the wire (private DNS-style resolution).
- Drop the free-text `Reason` field from reputation gossip so trust
  reports stop leaking application-layer text.
- Uniform `aether/2` handshake banner across all 7 language ports —
  removes the technology fingerprint that allowed network observers to
  identify CircleAether deployments.

### Fixed — Anti-spoofing / DDoS resistance

- Rate-limit + score the **authenticated** neighbour, not the spoofable
  `SourceUhid`. Closes the spoof-and-overload pattern the 1.6 audit
  caught.
- Sybil-proof reputation gossip — reports are weighted by **earned**
  trust, not raw standing. A flood of new identities can no longer
  manipulate the aggregate.
- Relay rate cap on discovery (`RequestRateLimiter`) — one flooder can
  no longer drain the shared aggregate for everyone else.
- Fix rate-limiter ordering so the per-neighbour bucket evaluates before
  the global aggregate.

### Added — `IRoutingService.HandleRouteRequestAsync(...)` link-layer sender

Anti-spoofing fix surfaced a new parameter on the routing service. Test
doubles must implement it; the new signature is the 1.7.0 wire contract.

### Added — 8-language parity

ERID + the privacy hardening above proven byte-identical across **C#**,
**TypeScript**, **Go**, **Python**, **Rust**, **Kotlin**, **Swift**
(Mac-gated), and **C**. Conformance corpus in `tests/cross-language/`.

### Compatibility

Non-breaking for callers. Test doubles of `IRoutingService` must
implement the new `linkLayerSenderUhid` parameter; the change is
required for any custom fake or replay in downstream test suites.

### Tooling / housekeeping

- Coordinated dep-major migration: **Kotlin 2.2 + Gradle 9 + kotest 6**,
  **RustCrypto v2** (criterion → divan), **Microsoft.NET.Test.Sdk 18.6**,
  **coverlet 10.0**, **TS dev deps**, **golang.org/x/crypto 0.51**, and
  five GitHub Actions to current majors.
- Kotlin AOSP-Soong compatibility: hand-rolled JSON in 4 wire types.
- Swift fix-ups: actor-isolated monitor config setters; off-by-one in
  the confidence-progression unit test.

---

## [1.6.2] — 2026-06-10

ABMF cross-language **numeric parity proof**. Adds an executable conformance
oracle and fixes six silent cross-language divergences it caught — bugs that
would have made the 8 SDKs report different bandwidth numbers or pick different
transports for the same inputs, with no error anywhere.

### Added — `tests/cross-language/bandwidth-fixtures.json`

A deterministic conformance corpus (3 probe-ack + 4 RTO + 5 PHY-cap + 7
estimator + 3 director cases) with expected outputs generated from the C#
reference. Every SDK drives this same corpus and must produce identical
results — integer/enum fields exact, floats within 0.01. This is the bandwidth
analogue of `uri-fixtures.json`. Drivers added in all 8 languages
(`BandwidthFixtureTests` / `fixture_test.go` / `test_bandwidth_fixtures.*` / etc.).

### Changed — BDP derives from the effective (PHY-capped) rate

`BandwidthSample.BdpBytes` is now computed from the **effective** rate
(`min(BtlBw, PhyCap)`), not the raw BtlBw. The BDP must size the in-flight
window to the rate the link can actually carry. A discriminating fixture
(`phy_hint_caps_estimate`, `bdpBytes: 5`) locks this. Applied to all 8 SDKs.

### Fixed — six divergences surfaced by the corpus

1. **TS** — `Math.round` where C# casts `(long)` (truncates). 937.5 → 938 vs 937.
   Changed all rate/BDP/available derivations to `Math.trunc`.
2. **Kotlin** — `srtt`/`rttVar` floored to whole milliseconds via `.toLong()`
   (2.8125 → 2.0). Now built from nanoseconds, preserving fractional ms.
3. **C** — constructor seeded `max_bps` into the BtlBw max-filter window, so the
   first ~10 samples reported `max(seed, real_rate)`. Now leaves the window empty
   (initial display snapshot still shows max_bps, matching C#).
4. **Rust** — `get_estimates` seeded the matrix from live estimators on every
   query, making the unknown-peer fallback dead code (returned Wi-Fi Direct
   instead of the lowest-power BLE). Now a pure matrix read, matching C#.
5. **Go / TS / Kotlin / Swift / Rust / C** — BDP computed from raw BtlBw instead
   of the effective rate (see "Changed" above).
6. **Swift** — `BandwidthDirector` mutated an estimator actor's
   `onSampleImproved` across the actor boundary (Swift-6 compile error on macOS,
   missed by the Windows typecheck). Added `addSampleImprovedHandler` so the
   append happens inside the actor.

(The earlier 1.6.1 audit also fixed the `bdpBonus` 0.0-vs-1.0 split and a Kotlin
`Double.MIN_VALUE` sentinel bug — see that entry.)

### Verification

- C# Core suite: **844/844**. Fixture oracle: 22/22.
- Go 22, Python 22, TypeScript 22, Kotlin 22, Rust 22, C 22 fixtures — all pass.
- Swift typechecks clean (strict concurrency, Swift 6); macOS CI runs its 22.
- macOS: C `ctest` BandwidthTests pass; Swift `BandwidthFixtureTests` run on CI.

### Why
Most protocols never prove cross-language numeric identity — they assume it and
ship drift. AetherNet now proves it with an oracle that fails loudly on any
divergence. Six real bugs in one pass is the evidence that "identical by
construction" was never enough.

---

## [1.6.1] — 2026-06-10

ABMF cross-language completion + consistency pass. Brings the Bandwidth
Measurement Framework to all 8 SDKs and fixes three defects surfaced by a
cross-language audit.

### Added — ABMF ports to all 7 non-C# SDKs

Go, Python, TypeScript, Kotlin, Swift, Rust, and C now implement the full
ABMF surface introduced in 1.6.0 (C#):
- `BandwidthEstimator` (BBRv3 BtlBw + RTprop + RFC 6298 + PHY RSSI cap + confidence tiers)
- `BandwidthDirector` (cross-transport matrix + gossip warm-start)
- `NodeActivityMonitor` (activity state + per-transport stats + subscribe)
- Packet types `BandwidthProbe (53)`, `BandwidthAck (54)`, `BandwidthGossip (55)`

Test counts: Go 27, Python 55, TypeScript 32, Kotlin 24 (bandwidth), Rust 24,
C 39, Swift 36 (Mac CI). C# 49.

### Fixed

1. **`ActivePeers` always reported 0.** The C# `NodeActivityMonitor` declared an
   `activePeers` counter but the tick never incremented it — so a node moving
   real traffic showed "0 peers" on any UI bound to the snapshot. Added
   peer-aware `RecordIngress(transport, peerUhid, bytes)` /
   `RecordEgress(transport, peerUhid, bytes)` overloads + a peer-last-seen
   table; the tick now counts distinct peers active within the idle window and
   prunes stale entries. Fixed identically across all 8 SDKs.

2. **Transport-selection scoring diverged across languages.** The BDP-fit bonus
   for oversize payloads was `0.0` in C#/TypeScript/Kotlin/Swift/C but `1.0` in
   Go/Python/Rust (those agents read the spec prose, not the reference). `0.0`
   collapses every oversize-payload candidate's score to zero, degrading
   selection to a tie-break instead of ranking by bandwidth. Unified to the
   **neutral `1.0`** everywhere so `RecommendTransport` ranks identically in all
   8 languages.

3. **Kotlin `RecommendTransport` could return null for a valid peer.** Used
   `Double.MIN_VALUE` (the smallest *positive* double) as the best-score
   sentinel; a first candidate scoring 0 failed `score > bestScore` and was
   skipped. Changed to `Double.NEGATIVE_INFINITY` to match C#'s `double.MinValue`
   semantics.

### Why
"All core AetherNet functions should be on AetherNet" — and consistently. A
bandwidth framework that selects different transports in Kotlin vs Go is worse
than none. The audit that caught items 2 and 3 is exactly why every port drives
toward a single reference.

---

## [1.6.0] — 2026-06-10

### Added — AetherNet Bandwidth Measurement Framework (ABMF)

First release of a complete, standards-exceeding bandwidth measurement layer.
No existing protocol (TCP, QUIC, BBRv3, GCC/RMCAT) addresses multi-transport
mesh bandwidth with UI-surfaceable activity state.

**Core interfaces (`src/AetherNet.Core/Bandwidth/`):**
- `IBandwidthEstimator` — per-transport BBRv3-inspired state machine: BtlBw
  max-filter, RTprop min-filter, RFC 6298 SRTT/RTTVAR, confidence tiers.
- `IBandwidthProbeService` — active probing via `BandwidthProbe`/`BandwidthAck` packets.
- `IBandwidthDirector` — cross-transport synthesis + gossip warm-start.
- `INodeActivityMonitor` — observable activity state + per-transport stats for UI.
- `BandwidthSample`, `BandwidthProbeAck`, `BandwidthGossipPayload`,
  `NodeActivitySnapshot`, `TransportActivitySnapshot`, `NodeActivityState` — wire models.

**Reference implementations (`src/AetherNet.Transport/Bandwidth/`):**
- `BandwidthEstimator` — BBRv3 BtlBw max-filter + RTprop + RFC 6298 + PHY RSSI capping.
- `BandwidthDirector` — BDP-matrix transport selector + gossip coordinator.
- `NodeActivityMonitor` — 500 ms sampling loop; zero-dep `MeshSubject<T>` observable.

**New packet types:**
- `BandwidthProbe (53)` — active probe with send timestamp.
- `BandwidthAck (54)` — four-timestamp ack for clock-sync-free RTT.
- `BandwidthGossip (55)` — gossip warm-start on handshake.

**What exceeds existing standards (RFC 6298, RFC 9002/BBRv3, RFC 8836/GCC):**
1. **Cross-transport BDP matrix** — simultaneous BLE/Wi-Fi Direct/NearLink measurement.
2. **Gossip warm-start** — new sessions start with a measured estimate, not zero.
3. **PHY-layer RSSI capping** — BLE RSSI constrains estimates before probes complete.
4. **UI-surfaceable activity monitor** — `NodeActivityState` (Offline/Idle/Active/Busy/Degraded),
   per-transport utilization fraction, observable stream for dashboards and status bars.
5. **Confidence tiers** — explicit Low/Medium/High quality signal for ABR consumers.
6. **Formal convergence proof** — `formal/bandwidth-convergence.pnml`.

**Documentation:** `docs/bandwidth-estimation.md` — full algorithm specification,
RSSI calibration tables, transport selection scoring, gossip protocol.

**Tests:** 46/46 bandwidth tests pass (BandwidthEstimatorTests, NodeActivityMonitorTests,
BandwidthDirectorTests). Full Core suite: **819/819 pass**.

---

## [1.5.0] — 2026-06-09

Second move-upstream wave: two more protocol-level classes promoted out of
`AetherMedia.LocalLibrary` into the AetherNet packages that own their domain.
Neither class ever had any media-specific code; they were just living in the
wrong repo.

### Added — `AetherNet.Security.AesGcmEnvelope`

Canonical AES-256-GCM envelope for self-to-self payloads. Wire layout:
`[nonce(12)][tag(16)][cipher(N)]`. The same envelope is used by
scrobbles, bookmark + play-history sync, message-draft sync, vault-shard
metadata, and any other sender→self payload on the mesh — so a single
shared encryption pipeline keeps the key-management story honest (one
user key, one envelope, one decrypt path).

- `Encrypt(byte[] key, ReadOnlySpan<byte> plaintext) → byte[]` (random nonce per call)
- `Decrypt(byte[] key, byte[] envelope) → byte[]`
- `KeySize = 32` (AES-256)

Promoted from `AetherMedia.LocalLibrary.Audio.Mesh.AesGcmEnvelope`.

### Added — `AetherNet.Forge.MeshPackageDistributor`

Generic mesh-distribution layer that composes
`IForgeService` + `IContentService` + `IAetherNetIncentiveProvider` into a
single publish/fetch/relay-credit pipeline. Originally built for media
plugin packages (skins, Milkdrop presets, AVS effects) but the mechanism
is fully generic — any AetherNet consumer wanting to distribute any kind
of package by stable identifier (plugins, themes, code-cache artifacts,
shader presets) now has a one-line API.

- `PublishAsync(packageId, payload, contentType, ct)` → `ForgeEntry`
- `TryFetchAsync(packageId, ct)` → `byte[]?` (cache-hit → direct path,
  cache-miss → `IDirectoryService.ResolveAsync` → chunk request →
  assemble → re-cache)
- `RecordChunkRelayAsync(packet, ct)` → drives `IAetherNetIncentiveProvider`
- `SkinPackageId(name)` / `PresetPackageId(family, name)` / `PluginPackageId(id, version)` — generic stable-identifier conventions
- `IntegrityHash(payload)` — SHA-256 over the bytes

Maps to formal models `forge-integrity`, `content-bitmap`, `forge-eviction`.

Promoted from `AetherMedia.LocalLibrary.Audio.Mesh.MeshPackageDistributor`.

### Changed

- `AetherNet.Forge` now `ProjectReference`s `AetherNet.Content` (was just `Core`).
  Required because `MeshPackageDistributor` calls `IContentService`.

### Verification

- New tests: `tests/AetherNet.Core.Tests/Security/AesGcmEnvelopeTests.cs`
  (13 cases), `tests/AetherNet.Core.Tests/Forge/MeshPackageDistributorTests.cs`
  (21 cases). **34/34 pass** on net10.0.
- Full Core test suite: **green**.
- Downstream `AetherMedia.LocalLibrary.Tests`: **192/192 pass** on net9.0
  and net10.0.
- Downstream `AetherMedia.Social.Tests`: **68/68 pass** on net9.0 and net10.0.

### Why
"All core AetherNet functions should be on AetherNet." Following the
1.3.0 `MeshInvariants` move and the 1.4.0 `aether://` URI scheme, this
wave brings the symmetric-encryption envelope and the generic
mesh-package distributor where they belong — the protocol repo — so
every C# consumer (Bruh!, SDPKT, txtMe!, third-party) can use them
without taking a transitive dependency on `AetherMedia`.

---

## [1.4.0] — 2026-06-09

### Added — `aether://` URI scheme

New first-class URI scheme for addressing resources on the Aether mesh. A URI
like `aether://KXJB7-MN2P4/content/sha256-abc?codec=opus#t=1m30s` parses
identically across all 8 SDKs and dispatches to a per-app handler manifest.

**C# reference implementation (`AetherNet.Core/Uri/`)**

- `AetherUri` — readonly struct, immutable value. `Parse(s)` / `TryParse(s, out u, out err)`.
- `AetherUriBuilder` — fluent builder.
- `AetherUriException` — parse/build/dispatch failure.
- `AetherUriHandlerDescriptor` — `(handlerName, pathTemplate, expectedQueryKeys, description)`
  with `{param}` route capture.
- `AetherUriHandlerManifest` — per-app registry of handlers with `Resolve(uri)`.
- `IAetherUriRouter` + `AetherUriRouter` — thread-safe in-process dispatcher.

**Documentation**

- `docs/aether-uri-scheme.md` — RFC-style ABNF grammar, design principles,
  reserved-handler list, security notes, cross-language conformance contract.

**Cross-language conformance corpus**

- `tests/cross-language/uri-fixtures.json` — 14 valid + 11 invalid + 6 manifest
  cases. Every AetherNet SDK MUST drive this corpus through its parser; the
  fixture is the source of truth for byte-equal canonical output.

**Tests**

- `tests/AetherNet.Core.Tests/Uri/` — 58 hand-written + 32 fixture-driven =
  90/90 pass.
- Full Core test suite: **713/713 pass** on net10.0.

### Why
Apps need a stable, OS-routable address format. Without it, deep-links,
QR codes, and cross-app navigation (AetherMedia opening a watch session shared
via AetherTxTMe) cannot work. `aether://` is that contract.

### Language ports — full 8-SDK coverage

| SDK | Location | Tests | Verification |
|-----|----------|-------|--------------|
| C# (reference)   | `src/AetherNet.Core/Uri/`                       | 90/90 pass         | `dotnet test` net10.0 |
| Go               | `go/uri/`                                       | 90 cases pass      | `go test` + `go vet` + `-race` clean |
| Python           | `python/aethernet/uri/`                         | 87 pass            | `pytest` + `pyflakes` + `ruff` clean |
| TypeScript       | `typescript/src/uri/`                           | 62 pass            | `vitest`, `tsc --noEmit` clean (scope) |
| Kotlin           | `kotlin/src/main/kotlin/aethernet/uri/`         | 123 pass           | `./gradlew test` BUILD SUCCESSFUL |
| Rust             | `rust/src/uri/`                                 | 60 pass            | `cargo test` + `cargo build --release` clean |
| Swift            | `swift/Sources/AetherNetProtocol/URI/`          | type-check clean   | `swiftc -typecheck -strict-concurrency=complete -swift-version 6`; Mac/Linux CI runs full XCTest |
| C                | `c/src/aethernet_uri.c` + `c/include/aethernet/aethernet_uri.h` | 63 pass | gcc `-Wall -Wextra -Werror` clean; Mac cmake+ctest verified post-push |

Every SDK drives the same `tests/cross-language/uri-fixtures.json` corpus
(14 valid + 11 invalid + 6 manifest cases) — byte-equal canonical output is
the conformance contract.

---

## [1.3.0] — 2026-06-09

### Added — AetherNet.Content.Diagnostics.MeshInvariants

Promoted the formal-property runtime predicates from
`AetherMedia.LocalLibrary.Audio.Mesh.MeshInvariants` to
`AetherNet.Content.Diagnostics.MeshInvariants`. Core AetherNet functions
belong on AetherNet — every C# consumer (Bruh!, SDPKT, txtMe!, third-party)
can now use these without depending on the AetherMedia package.

Five existing predicates moved (unchanged behaviour, dependency on
`MeshPackageDistributor.IntegrityHash` inlined to `SHA256.HashData`):

- `DtnCustodyEventuallyTerminates` ← `formal/dtn-custody`
- `MultiDeviceSyncConverges` ← `formal/multi-device-sync`
- `ContentBitmapEventuallyComplete` ← `formal/content-bitmap`
- `ForgeIntegrity` ← `formal/forge-integrity` (now self-contained)
- `StreamSequenceMonotonic` ← `formal/stream-abr`

Three new predicates added (closes `02_REMAINING_WORK.md` §10):

- `WatchTogetherBoundedLatency(hostMs, followerMs[], toleranceMs)` ←
  `formal/watch-together-timed`. Follower drift after RTT compensation must
  stay within tolerance (default 100 ms).
- `OutboxBounded(currentDepth, maxDepth)` ← `formal/outbox-backpressure`.
  Outbox queue never exceeds its cap; new work is rejected at the limit.
- `ByzantineQuorumReached<T>(votes, out agreed, faultTolerance = N/3)` ←
  `formal/byzantine-routing`. Agreement requires (N − f) peers reporting
  the same value; gates cover-art / lyric / news-source / route-reply trust.

### Internal

- All 6 C library repo-health fixes (commits `54c6431` → `ecbecb7`) shipped
  along with 1.3.0: `aethernet_transport_metrics_t` + `_rank_entry_t` + macro
  + vtable fields; `aethernet_fec_codec_t`; `aethernet_blake3` + macro + impl;
  `max_range_meters` vtable field; `aethernet_gossip.h` `size_t` include;
  `test_signal_session.c` line-continuation repair; in-process transport
  global-callback + metrics implementation. Mac cmake build now passes
  end-to-end with 24/24 ctest tests green (was build-blocked under #62).

### Tests

- AetherNet.Core.Tests: 655/655 pass (was 628 in 1.2.0 — +27 new tests for the
  3 new predicates and surrounding hardening)
- C library: 24/24 ctest pass on Mac (rustc/cmake/libsodium/cjson/blake3 toolchain)

### Migration from 1.2.0

Consumers of `AetherMedia.LocalLibrary.Audio.Mesh.MeshInvariants` should
update the `using` to `AetherNet.Content.Diagnostics` and the
`PackageReference` to `AetherNet.Content` 1.3.0. The five existing predicates
keep identical signatures and behaviour.

---

## [1.2.0] — 2026-06-07

### Added — consumer-protocol-surface (Wave 16 / 17)

Three additive interface extensions surfaced while wiring
AetherMedia.LocalLibrary against AetherNet 1.1.0. All non-breaking
(default interface methods + new event handlers + new packet types in
previously-reserved enum slots). Existing consumers compile and run
unchanged.

- **`IDtnService.BundleReceived` event** — fires when a DTN bundle
  addressed to the local node arrives. Distinct from `BundleDelivered`
  (which fires on the SENDER side once a delivery receipt flows back).
  Subscribers that want to know "a bundle arrived for me" now have a
  clean signal — previously they had to inspect `HandleAsync(packet)`
  indirectly via the host shell. Closes [#59](https://github.com/bhengubv/aether-protocol/issues/59).
- **`IDirectoryService` — application-layer name resolution** — new
  interface in `AetherNet.Content` that maps human/application names
  (e.g. `"podcast:abc123"`, `"reel:hash"`, `"album:artist/title"`) to
  `ContentDescriptor`. Closes the gap where mesh-first fetchers had to
  derive a fake content key from `(artist + album)` etc. because
  `IContentService.BroadcastBitmapAsync` is `rootHash`-keyed.
  - Two new packet types: `NamePublish = 38`, `NameQuery = 39`
    (snake_case JSON wire format for cross-language interop)
  - Methods: `PublishAsync(name, descriptor)`, `ResolveAsync(name, timeout?)`,
    `ListNamesAsync()`, `HandleAsync(packet)`
  - Event: `EntryAnnounced`
  - DI registration: `AddDirectory()` (requires `AddRouting()`)
  - Closes [#60](https://github.com/bhengubv/aether-protocol/issues/60).
- **`IAetherNetIncentiveProvider.RecordCreatorTipAsync`** — new
  default-method on the existing extensibility interface. Distinct from
  `RecordRelayAsync` (which records relay credit for nodes forwarding
  bytes); this records direct creator → consumer settlement (the user
  who AUTHORED the content). Hosts (SDPKT, BhenguPay) wire their
  settlement logic; default no-op preserves backward compatibility.
  Closes [#61](https://github.com/bhengubv/aether-protocol/issues/61).

### Cross-language

The 7 non-C# implementations ship the same three additions with
language-idiomatic patterns (callbacks/channels for events, suspend/
async functions for futures). Wire format is byte-equal across all 8
languages via snake_case JSON. Per-language status as of 1.2.0 release:
Go / Python / TypeScript / Kotlin fully build + test green on dev
machines. Swift / Rust / C verified syntax-clean (`swiftc -parse` /
`cargo check` / `gcc -fsyntax-only`); full build verification awaits
Linux CI on this tag.

### Internal — 8-language surface

628/628 C# Core tests pass (was 615, +13). 11/11 Soak tests pass.
Tests added per language: Go +14, Python +16, TypeScript +12,
Kotlin +13, Swift +13 (syntax-verified), Rust +14 (syntax-verified),
C +11 (syntax-verified). No regressions across any language.

---

## [1.0.1] — 2026-05-21

### Fixed
- `ITransportService.ts` now exports `PerTransportMetrics` and `rankTransports`
  (were missing, causing all `transport_rank.test.ts` tests to fail at import)
- `InProcessTransport` now implements `metrics: PerTransportMetrics` and records
  a sample on each successful delivery (fixes `transport_inprocess.test.ts`
  metrics assertions)
- `PROTOCOL_SPEC.md` `SosPriority` corrected from `999` to `255` (byte overflow)
- `PROTOCOL_SPEC.md` `DefaultChunkSizeBytes` corrected from `262144` to `8192`
  (mesh-correct value matching all runtime implementations)

---

## [1.0.0] — 2026-05-21

First stable release. All eight language implementations (C#, Kotlin, Swift,
Rust, TypeScript, Go, Python, C) are wire-compatible and publish to their
respective package registries from a single CI/CD pipeline.

### Added

**Core protocol**
- AODV-based mesh routing with Kalman-filtered transport selection
  (`PredictiveTransportSelector`)
- RREQ deduplication with TTL-based eviction
  (`DeduplicationWindowSeconds = 300`) — closes replay-DoS vector
- Signal Protocol Double Ratchet end-to-end encryption for all peer messaging
- Minimum packet length enforced at 43 bytes in both C# and TypeScript
  deserialisers (was incorrectly 31)

**Services**
- `IStreamingService` — live broadcast, segment publishing, ABR bandwidth
  estimation, active-stream enumeration
- `IWatchTogetherService` — watch-party hosting/joining, play/pause/seek/speed
  sync, live emoji reactions, BitTorrent broadcast, ChipIn crowdfunding
- `IVideoCallService` / `IGroupVideoService` — 1-to-1 and multi-party video
  with automatic FullMesh → SFU topology switch
- `IVoiceCallService` / `IGroupVoiceCallService` — audio-only calls and
  group voice rooms
- `IContentService` — chunked P2P file distribution with hash verification
  and chunk reassembly
- `IDtnService` — store-and-forward bundle delivery for offline peers
- `IMessagingService` — Signal-encrypted direct messaging with outbox retry;
  zero-plaintext-persistence security guarantee
- `IReputationGossipService` — peer reputation scoring gossiped across mesh
- `IAnomalyDetector` — traffic-pattern anomaly detection
- `ISosBroadcastService` — priority-255 emergency broadcast interrupting all
  lower-priority traffic
- `IHandshakeService` — peer capability negotiation on connect
- `IRoutingService` — AODV route discovery and maintenance
- `ITransportManager` — pluggable transport layer (BLE, Wi-Fi Direct,
  NearLink, NFC, LoRa, HTTP relay)

**Extensibility**
- `IAetherNetAiProvider` — AI integration point (route suggestion, transport
  biasing, threat assessment); null-provider contract guarantees safe
  unconditional call on all methods
- `NullAetherNetAiProvider` — canonical reference implementation; allocation-free
  on hot path
- `IAetherNetIncentiveProvider` — node-tipping / relay-incentive hook
- `IAetherNetBackendClient` — optional cloud-relay fallback

**Identity**
- `AetherNetTag` — human-readable Ed25519-derived identifiers (e.g. `KXJB7-MN2P4`)
- UHID-based routing; all packets signed to source UHID

**Android companions** (Blue / Green / White)
- `AetherNetGattServer` — BLE GATT server with companion-object packet parsing
  and TTL decrement; 23 JVM unit tests
- `AetherNetWifiDirectService` — Wi-Fi Direct transport with companion-object
  framing; 19 JVM unit tests
- `AetherNetHceService` — NFC HCE with companion-object AID recognition; 18
  JVM unit tests

**Infrastructure**
- Full CI across all 8 languages on every push to `main` / `develop`
- Coverlet coverage gate (80%) with exclusions for generated code and
  `[ExcludeFromCodeCoverage]` attributes
- Rust MSRV job (`1.75`) in CI
- Go module verification (`go mod verify`) in CI
- Benchmark regression gate — C# and Rust baselines enforced; failures are
  hard errors (exit 1)
- Source Link + deterministic builds; symbol packages (`.snupkg`)
- Single-command publish to all 8 registries on semver tag

**Documentation**
- Architecture overview, transport layer deep-dive, getting-started guide
- `SECURITY.md`, `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md`, `VERSIONING.md`

### Fixed

- RREQ replay-DoS: dedup cache previously evicted on size; now uses TTL
- Messaging outbox retry incorrectly incremented retry counter for
  zero-length (awaiting-session) messages, causing silent `Failed` state
- `catch {}` swallowing `OutOfMemoryException` in `PacketSerializer` — now
  `catch (Exception ex) when (ex is not OutOfMemoryException)`
- Minimum packet length constant corrected to 43 bytes in C# and TypeScript

### Changed

- `DefaultChunkSizeBytes`: spec corrected to `8192` (8 KB) — matches runtime;
  previous spec value of `262144` was copied from a TCP context and wrong for
  BLE/mesh transports
- `SosPriority`: spec corrected to `255` — matches runtime; previous spec
  value of `999` overflows a single byte

---

*Older entries will appear here as the project's history is backfilled.*
