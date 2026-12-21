# Implementation rules

Rules agreed while building this code, beside the conventions in [`CLAUDE.md`](../CLAUDE.md). Read
them before implementing. A rule that no longer holds is deleted here, not kept marked.

## Repo

1. The repo keeps only `main` and `develop`.
2. Names spell out "Windows", types as well as ids; `Win` stays only inside a proper name (WinTun,
   WinDivert).

## Code

3. A stop's cancellation goes in its own catch that rethrows, ahead of the catch-all, not in a
   `when` filter: it reads more easily.
4. A member is required when every platform has it. A setting with a natural default is a plain type
   set to that default, not a nullable one. Avoid `[SetsRequiredMembers]`: it ends the compiler's check
   of the required members for that constructor's callers, so one added later goes unset in silence. A
   constructor that takes another object's values takes the optional ones, and its caller gives the
   required ones in the object initializer, as `VpnAdapterSettings` does.
5. Migration code is marked `[Obsolete("Migration (YYYY-MM): drop a few months after it ships, with
   <what goes with it>")]`, so each call is marked too, by its `#pragma warning disable CS0618`. A
   migration method's name says so (`MigrateInstallId`) unless its class's does (`AppStorageMigration`).
   Compatibility code, what stays only so older callers keep working - an old option, an old name, an
   old protocol - carries a dated remark, never a `todo:`, which would list it among the todos:
   `Compatibility (YYYY-MM): <who still calls it>; drop <when>`, so it can be found and removed.
6. What only one head needs is configuration that head gives, never logic: a provider, a value or a flag, passed in
   from the platform's own code where the OS decides it (as the Android library fills the device's providers) or from
   the app's head where the product decides it. What uses it lives in the libraries (rule 27).
7. Native and OS helpers take names as parameters, never brand constants; a default is brand-neutral,
   and our products override it (`VhAppCommandName`).
8. A library never enforces the app id's format; it derives from it what the OS needs.
9. A helper is a private method, never a local function inside another method. A helper class is an
   `internal` class in a file of its own, not a class nested in the one it serves, unless it must reach
   that class's private members and nothing smaller would do.
10. A generic type that shares its name with another type has a file of its own, named for its type
    parameters' count, as .NET's own source does: `TimeoutItem_1.cs` beside `TimeoutItem.cs`. A
    generic type alone keeps the plain name.
11. No object made and dropped in one statement, kept alive only by the handlers it subscribed
    (`new X(...).Apply()`): a static method whose handlers capture what they need, as
    `AvaloniaWindowFit.Apply` does.
12. `Dispose` and `DisposeAsync` are a class's last members; only its nested types follow them.
13. A type with both closes: `Dispose` is the quick close, and may be ungraceful: it may abort a
    connection, skip a goodbye or drop what is unsent. It never waits: it releases what is local at
    once and starts its async closes without waiting for them, none of which may need what it
    releases. A QUIC object's quick close is its async close, started without waiting: that close
    waits only for its peer, nothing local is left to force, and nothing may count on it having
    ended. `DisposeAsync` is the graceful close, with a limit on each of its waits on the network.
    Async code calls `DisposeAsync`; a sync `Dispose` is called only from a callback the system makes
    synchronously, from the quick close that callback starts, and at termination once the graceful
    close has missed its deadline (rule 15).
14. A `Dispose` may come while `DisposeAsync` is still running. It releases each local resource
    once, by that resource's own atomic guard rather than the shared disposed flag, takes no lock
    that `DisposeAsync` holds across an await, and cancels what `DisposeAsync` waits for.
    `DisposeAsync` expects, after each await, that `Dispose` may have released what it uses; a
    second `DisposeAsync` waits for the first one's end.
15. Termination: the entry point gives the whole close one deadline within the system's stop budget,
    keeping time for the local cleanup. It awaits `DisposeAsync` up to that deadline, then calls
    `Dispose`; a sync system callback, such as Android's `OnDestroy`, calls `Dispose` at once. A
    close's steps that do I/O (a goodbye, a sync, a flush, a system command) each run in their own
    catch that logs the failure, so a failed one never skips the next, and nothing crashes; an async
    close may go through `TryDisposeAsync`, ours or not. A close handles its own failures where they
    arise, so a sync `Dispose` of our own types must not throw (CA1065), and its caller wraps it in
    neither a `TryDispose` nor a `finally`.
16. A token is passed down, never dropped: a method that waits, or calls one that takes a token, takes a
    `CancellationToken` as its last parameter, after its optional ones too (only a `params` array comes
    after it), and passes it on; a caller that leaves some of those optional ones out passes it by name
    (`cancellationToken: cancellationToken`). After optional parameters it is optional too (`= default`),
    and CA2016 flags a call that drops it; with none before it, it is required.
    `CancellationToken.None` is written only at a chain's head - a callback the system or the UI makes
    without one, an entry point, a fire-and-forget start, a constructor, a close. Work that must outlive
    its caller's cancel (a payment a provider has started, a build that serves every caller after the
    first, a stop that waits for a restart) is never on None either, as nothing may wait forever: it runs
    on a deadline of its own, long enough to end only work that would otherwise hang, which a comment
    there says; a step that then finds out what the cut work did, or records it, gets a fresh deadline,
    as the first one may be what ended it. A write that a cut would leave in part is no
    such work: it takes the token and replaces the file whole (`FileUtils.WriteAllTextAtomicAsync`), so
    a cancel or a crash leaves the old file. A method's own limit is a linked token
    (`CreateLinkedTokenSource`, `CancelAfter`) when its end is a cancel, and a `TimeSpan` beside the
    token when its end is an error of its own (`FileUtils.WaitOutSharingAsync` rethrows the last sharing
    error).
17. A method that waits on I/O - a file, the network, a delay between tries - returns a `Task`, and so
    do its callers, up to the head. It is sync only on a hot path, for a sync lock's own wait, where the
    I/O has no async form (SQLite opening its databases), or under a caller that is sync by contract
    and needs the answer before it returns, which then blocks on the task with `VhWaitSync` (Android's
    `OnStartCommand`, Avalonia's `Main`). The block is that caller's own: a method under it that waits
    is still async, even where that caller is its only one. A constructor is not such a caller: a type
    that must wait to be made gets a static async `Create`. The app's own state stays sync:
    `VpnHoodApp.Init` and the services it makes read their small files (settings, profiles, saved
    state, update state, the portal sign-in) sync, at the start or behind a sync property. Every head
    starts the app from such an entry point on the main thread (`OnCreate`, `FinishedLaunching`,
    `Main`), where a blocked task freezes the start if anything below awaits without
    `ConfigureAwait(false)`.
18. A LINQ query ends in its own `.ToArray()` or `.ToList()`, never in a collection expression: no
    `[.. query]`. ReSharper's `UseCollectionExpression`, which asks for just that, is off in
    `VpnHood.sln.DotSettings`. A spread takes what is a collection already.
19. A public type or member carries an XML doc comment written the way Microsoft's own libraries are
    (dotnet/runtime, ASP.NET Core): a `<summary>` for the caller that starts with a verb ("Gets or sets
    …", "Initializes a new instance of the … class.", "Occurs when …"); a `<param>` for every parameter
    and a `<returns>` for every result ("`<see langword="true"/>` if …; otherwise, `<see langword="false"/>`.",
    "A task that represents the asynchronous operation."); an `<exception>` for each exception thrown on
    purpose, saying when; and what the name does not say: units, the default, what null or zero means,
    thread safety, who disposes, which platform or rights it needs, in `<remarks>` when it takes more
    than a sentence. Overrides and interface implementations take `<inheritdoc/>`, plus a line of their
    own where they differ. No history and no implementation story: a comment on why code exists stays
    a `//` comment, for maintainers. A library whose public API is fully documented sets
    `VhApiDocsComplete` in its project, and from then on a missing or broken doc comment fails its
    build. An example in a doc comment or a README is a `#region Snippet:<Name>` of a test, copied by
    `pub/lib/Update-Snippets.ps1`; edit the region, then run the script.

## Design

20. The access-manager protocol needs to be compatible one way only: the access manager is updated
    first, so a new server may count on it, but the access manager keeps supporting old servers.
21. The access manager is under heavy load: rather a cost on the server than more requests to it.
    After an outage, the waiting requests are merged, never queued up to bombard it.
22. The service opens no UI and no links; the UI does, as on iOS.
23. A Debug build's name must stand out.
24. An updater runs apart from what it updates, as a standalone script: an app that fails to run
    must still get the release that fixes it.
25. The app UI, AppLogic and Core need no compatibility between them while nobody else uses them: they
    are published and changed together. A renamed member just changes, with its JSON: the app's API,
    `status --json`, and the files and calls between the app and its VPN service. Two things must
    keep working across versions. A settings file must still load: a renamed setting is migrated as
    its file loads, through the `Storage`, since tvOS keeps the app's files in its defaults. And the
    client and the server must still understand each other; for the access manager, see rule 20.
26. VpnHood.Net.Toolkit is the base every other project builds on, so it references no other project
    of ours. A reference it seems to need is a design question for the owner before it is added; a
    type it would need lives in the project that needs it, or behind an interface of its own there.
27. A head (`src/apps/<Product>/<Product>.<Platform>.<Channel>`) gives the app its options and its content, and holds
    no business and no wiring. It gives data (ids, keys, settings, colours, a feature on or off), content (its icon, its
    store's files, a film or a settings file it packs) and instances a library's package makes for it. It holds no
    class with behaviour (a provider, a tracker, a service), no choice between implementations, no reach into the UI's
    pages or another layer's inside, and no start, subscription or call order of a library's. A feature that seems to
    need code in a head belongs in a library, behind an option the head sets: a second head, a fork or the template
    then gets it by the same option, copying no code. The product's own project (`<Product>/<Product>`) holds what its
    heads share the same way, options and never behaviour. Met before it was a rule: the trackers' start, 40 lines in
    each of CONNECT's Android heads (2026-12-19), and CONNECT's own video ad, whose provider lived in the Play head,
    reached into the UI for its home, opened nothing on a TV, and could reach the Galaxy Store head only as a copy
    (2026-12-20).
