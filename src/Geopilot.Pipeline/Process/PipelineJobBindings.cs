using Geopilot.Pipeline.Ilitools;
using System.Collections.Immutable;

namespace Geopilot.Pipeline.Process;

/// <summary>
/// What the host binds to one processing besides its files: data it reads for the processing, e.g. from its
/// database, only when a step asks for it. A process asks for a binding with a constructor parameter of the binding's
/// interface and gets its own instance per parameter, or <see langword="null"/> where the host bound none. To add a
/// binding, define its interface and list it in <see cref="BindingTypes"/>; the process factory and the startup check
/// pick it up from there.
/// </summary>
internal sealed class PipelineJobBindings
{
    private static readonly HashSet<Type> BindingTypes = [typeof(IRefMappings)];

    private readonly ImmutableDictionary<Type, Func<BindingParameter, object>> factories;

    private PipelineJobBindings(ImmutableDictionary<Type, Func<BindingParameter, object>> factories)
    {
        this.factories = factories;
    }

    /// <summary>
    /// No bindings at all, what a processing gets from a caller outside the host.
    /// </summary>
    public static PipelineJobBindings None { get; } = new(ImmutableDictionary<Type, Func<BindingParameter, object>>.Empty);

    /// <summary>
    /// Whether a constructor parameter of <paramref name="type"/> receives a binding instead of a configured value.
    /// </summary>
    public static bool IsBindingType(Type type) => BindingTypes.Contains(type);

    /// <summary>
    /// These bindings plus one of <typeparamref name="TBinding"/>, which <paramref name="factory"/> creates anew for
    /// every constructor parameter of that type.
    /// </summary>
    /// <typeparam name="TBinding">The interface of the binding.</typeparam>
    /// <param name="factory">Creates the instance for a constructor parameter.</param>
    /// <exception cref="ArgumentException"><typeparamref name="TBinding"/> is not a binding type, or these bindings
    /// already hold one of it.</exception>
    public PipelineJobBindings With<TBinding>(Func<BindingParameter, TBinding> factory)
        where TBinding : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (!IsBindingType(typeof(TBinding)))
            throw new ArgumentException($"<{typeof(TBinding).FullName}> is not a binding type.", nameof(factory));

        return new(factories.Add(typeof(TBinding), factory));
    }

    /// <summary>
    /// A new instance of the binding of <paramref name="bindingType"/> for <paramref name="parameter"/>, or
    /// <see langword="null"/> where the host bound none.
    /// </summary>
    public object? Create(Type bindingType, BindingParameter parameter)
    {
        ArgumentNullException.ThrowIfNull(bindingType);

        return factories.TryGetValue(bindingType, out var factory) ? factory(parameter) : null;
    }
}

/// <summary>
/// The constructor parameter that receives an instance of a binding.
/// </summary>
/// <param name="StepId">The id of the step whose process declares the parameter.</param>
/// <param name="Name">The name of the parameter.</param>
internal sealed record BindingParameter(string StepId, string Name);
