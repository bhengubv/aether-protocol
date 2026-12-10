// SPDX-License-Identifier: MIT
using System.Text.Json;
using Aether.Shared.Cache;
using AetherNetNodeService.Ipc;

namespace Aether.Shared.State.Said;

/// <summary>
/// A class's state as AetherNetService last said it: what its screens draw, held in the app's store rather than in the
/// class, so a screen redraws when it changes instead of reading whatever was kept.
/// </summary>
public interface ISaid
{
    /// <summary>
    /// Whether the service has said yet. Until it has, everything else is its default, and a screen that cannot draw
    /// defaults waits for this.
    /// </summary>
    bool Known { get; }
}

/// <summary>What the service said a class holds, read as that class's state: from its push, or from asking.</summary>
/// <param name="Changed">The push that says the class changed: which state this is.</param>
/// <param name="Said">The state.</param>
public sealed record SaidAction(NodeOp Changed, ISaid Said);

/// <summary>Ask the service again what a class holds: after a page asked it to do something, or when nothing is known.</summary>
public sealed record AskSaidAction(NodeOp Changed);

/// <summary>Forget what a class holds, back to not known; every class's when <paramref name="Changed"/> is null.</summary>
public sealed record ForgetSaidAction(NodeOp? Changed);

public static partial class SaidRegistry
{
    /// <summary>One class whose state the app keeps.</summary>
    /// <param name="Get">What asks the service for it.</param>
    /// <param name="Changed">What the service pushes when it changes; the key the state is kept by.</param>
    /// <param name="State">Its state's type.</param>
    /// <param name="AskOnConnect">
    /// Asked as soon as the service is reached. A Lab's is not: it exists only once its page has made one, and is asked
    /// for then.
    /// </param>
    public sealed record Entry(NodeOp Get, NodeOp Changed, Type State, bool AskOnConnect);

    // Made on first use, not as fields: a field here could be initialised before All, which sits in another file of
    // this class, and the order of those is the compiler's.
    private static IReadOnlyDictionary<NodeOp, Entry>? _byChanged;
    private static IReadOnlyDictionary<Type, Entry>? _byState;

    /// <summary>Every class, by the push that says it changed.</summary>
    public static IReadOnlyDictionary<NodeOp, Entry> ByChanged => _byChanged ??= All.ToDictionary(e => e.Changed);

    /// <summary>Every class, by its state's type.</summary>
    public static IReadOnlyDictionary<Type, Entry> ByState => _byState ??= All.ToDictionary(e => e.State);

    /// <summary>What the service sent, read as the class's state; null for an empty answer.</summary>
    public static ISaid? Read(Entry entry, byte[] body)
        => body is { Length: > 0 } ? (ISaid?)JsonSerializer.Deserialize(body, entry.State, ServiceMenu.Json) : null;
}
