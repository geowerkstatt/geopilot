namespace Geopilot.Pipeline;

/// <summary>
/// Resolves a compiled <see cref="InputValue"/> to a concrete value and coerces it to the type of
/// the process run method parameter it feeds. References (step outputs and files) are resolved
/// through the supplied <see cref="ReferenceResolver"/>.
/// </summary>
internal static class InputBinder
{
    /// <summary>
    /// Resolves <paramref name="input"/> and coerces it to <paramref name="target"/>. Whether the
    /// target is a list or a single value decides the coercion: a list target collects its elements,
    /// while a single target expects one value (a one element list is unwrapped and a longer list is
    /// rejected). A missing input (<see langword="null"/>) is treated like a null value.
    /// </summary>
    /// <param name="target">The parameter the value is bound to.</param>
    /// <param name="input">The compiled input value, or <see langword="null"/> when none is configured.</param>
    /// <param name="resolve">Resolves a reference (a step output or a file) to its runtime value.</param>
    /// <returns>The value to pass to the process run method parameter.</returns>
    /// <exception cref="PipelineRunException">The input cannot be resolved or does not fit the target.</exception>
    internal static object? Bind(BindingTarget target, InputValue? input, ReferenceResolver resolve)
    {
        if (TryGetListElementType(target.Type, out var elementType))
            return BindToList(target, elementType, input, resolve);

        return BindToSingleValue(target, input, resolve);
    }

    /// <summary>
    /// Determines whether the parameter is a list the binder fills: an array or the
    /// <see cref="IEnumerable{T}"/> interface itself. Concrete collection types such as
    /// <c>List&lt;T&gt;</c> are deliberately not treated as lists. Reports the element type on success.
    /// </summary>
    internal static bool TryGetListElementType(Type parameterType, out Type elementType)
    {
        if (parameterType.IsArray)
        {
            elementType = parameterType.GetElementType()!;
            return true;
        }

        if (parameterType.IsGenericType && parameterType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
        {
            elementType = parameterType.GetGenericArguments()[0];
            return true;
        }

        elementType = typeof(object);
        return false;
    }

    /// <summary>
    /// The element type when a value of <paramref name="type"/> is a collection the binder spreads (any
    /// <see cref="System.Collections.IEnumerable"/> other than a string), or <see langword="null"/>
    /// otherwise. The type-level counterpart of <see cref="TryAsCollection"/>; a non-generic enumerable
    /// yields <see cref="object"/>.
    /// </summary>
    internal static Type? SpreadableElementType(Type type)
    {
        if (type == typeof(string) || !typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
            return null;

        if (type.IsArray)
            return type.GetElementType();

        var enumerableInterface = new[] { type }
            .Concat(type.GetInterfaces())
            .FirstOrDefault(candidate => candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>));

        return enumerableInterface?.GetGenericArguments()[0] ?? typeof(object);
    }

    /// <summary>
    /// Binds to a single valued parameter. A resolved list contributes its only element; an empty
    /// list or a null value becomes null, which is accepted only when the parameter is nullable.
    /// </summary>
    private static object? BindToSingleValue(BindingTarget target, InputValue? input, ReferenceResolver resolve)
    {
        var resolved = ResolveToSingleValue(target, input, resolve);
        if (resolved.Value is null)
        {
            if (target.IsNullable)
                return null;

            throw new PipelineRunException(MissingSingleValueMessage(target, resolved));
        }

        if (RawValueConverter.TryConvert(resolved.Value, target.Type, out var converted))
            return converted;

        throw new PipelineRunException(
            $"Input for parameter '{target.Name}' of type <{resolved.Value.GetType().Name}> cannot be converted to <{target.Type.Name}>.");
    }

    /// <summary>
    /// Explains why a single valued parameter ended up without a value. A parameter that is empty
    /// because the step it reads from was skipped names that step, and one that reads a start input
    /// without an answer names the start input, so the cause is not mistaken for a wrong reference.
    /// </summary>
    private static string MissingSingleValueMessage(BindingTarget target, ResolvedInput resolved) => resolved.AbsentReference switch
    {
        InputValue.StepOutputReference stepOutput =>
            $"Input for parameter '{target.Name}' references '{stepOutput.StepId}.{stepOutput.OutputName}', but step '{stepOutput.StepId}' was skipped and the parameter is not nullable.",
        InputValue.StartInputReference startInput =>
            $"Input for parameter '{target.Name}' references start input '{startInput.Id}', which has no answer, and the parameter is not nullable.",
        _ => $"Input for parameter '{target.Name}' is null, but the parameter is not nullable.",
    };

    /// <summary>
    /// Reduces an input to the one value a single valued parameter expects. Every source contributes
    /// its candidates, spread one level exactly as a list target spreads them, and the result must be a
    /// single candidate: none becomes null, one is that value, and more than one is rejected. A written
    /// sequence is therefore reduced like the sources written on their own, which is what lets several
    /// sources, of which all but one yield nothing, still yield the one value.
    /// <para>
    /// When no candidate is left, an absent source is preferred over an empty or null one for the
    /// failure message, because naming the step that did not run is the more specific diagnosis. With
    /// several sources yielding nothing, the message therefore names an absent one even if an empty
    /// source would have been just as much the cause.
    /// </para>
    /// </summary>
    private static ResolvedInput ResolveToSingleValue(BindingTarget target, InputValue? input, ReferenceResolver resolve)
    {
        var resolvedItems = input is InputValue.Sequence sequence
            ? sequence.Items.Select(item => Resolve(item, resolve)).ToList()
            : [Resolve(input, resolve)];

        var candidates = new List<object?>();
        foreach (var item in resolvedItems.Where(item => !item.IsAbsent))
            AppendSingleValueCandidates(target, candidates, item.Value);

        // Nothing left means no source yielded a value; keep an absent one so a failure can name it.
        return candidates.Count == 0
            ? resolvedItems.FirstOrDefault(item => item.IsAbsent)
            : ResolvedInput.Of(UnwrapToSingleValue(target, candidates));
    }

    /// <summary>
    /// Adds a resolved value to the candidates for a single valued parameter, spreading one level the
    /// same way <see cref="AppendToList"/> does for a list target: a value that already is the target
    /// type counts as one candidate, a collection contributes its items, and anything else counts as
    /// one candidate. Conversion happens afterwards, on the single surviving candidate.
    /// <para>
    /// A source that resolved to null contributes nothing, so all three ways of having no value count
    /// alike: a null, an empty collection and an absent source. A nullable output wired next to another
    /// source would otherwise occupy the one slot the parameter has, and the more sources a parameter
    /// gathers from, the likelier one of them is nullable. A collection that <em>contains</em> a null
    /// still contributes that null, because there the source did yield an element.
    /// </para>
    /// </summary>
    private static void AppendSingleValueCandidates(BindingTarget target, List<object?> candidates, object? value)
    {
        if (value is null)
            return;

        if (target.Type.IsInstanceOfType(value))
        {
            candidates.Add(value);
        }
        else if (TryAsCollection(value, out var items))
        {
            candidates.AddRange(items);
        }
        else
        {
            candidates.Add(value);
        }
    }

    /// <summary>
    /// Unwraps a list to the single value a parameter expects: zero elements become null, exactly one
    /// is that element, and more than one cannot be a single value and is rejected.
    /// </summary>
    private static object? UnwrapToSingleValue(BindingTarget target, List<object?> items) => items.Count switch
    {
        0 => null,
        1 => items[0],
        _ => throw new PipelineRunException(
            $"Input for parameter '{target.Name}' resolved to {items.Count} values, but a single value is required."),
    };

    /// <summary>
    /// Binds to a list parameter (an array or <see cref="IEnumerable{T}"/>). A written sequence
    /// contributes each of its items, and a missing (unwired) input yields an empty list. Any other
    /// input contributes its single resolved value; a resolved null means there is no list and is
    /// accepted only when the parameter is nullable. An absent input contributes nothing, so a
    /// reference to a skipped step leaves the list as it is, exactly like an unwired input.
    /// </summary>
    private static Array? BindToList(BindingTarget target, Type elementType, InputValue? input, ReferenceResolver resolve)
    {
        var elements = new List<object?>();

        if (input is InputValue.Sequence sequence)
        {
            foreach (var item in sequence.Items)
            {
                var resolvedItem = Resolve(item, resolve);
                if (!resolvedItem.IsAbsent)
                    AppendToList(target, elementType, elements, resolvedItem.Value);
            }

            return CreateArray(elementType, elements);
        }

        if (input is null)
            return CreateArray(elementType, elements);

        var resolved = Resolve(input, resolve);
        if (resolved.IsAbsent)
            return CreateArray(elementType, elements);

        if (resolved.Value is null)
        {
            if (target.IsNullable)
                return null;

            throw new PipelineRunException($"Input for parameter '{target.Name}' is null, but the parameter is not nullable.");
        }

        AppendToList(target, elementType, elements, resolved.Value);
        return CreateArray(elementType, elements);
    }

    /// <summary>
    /// Adds a resolved value to the list under construction. A value that already is the element type
    /// becomes a single element; this is what lets a <c>list&lt;string&gt;</c> land as one row inside
    /// a <c>list&lt;list&lt;string&gt;&gt;</c> rather than being spread. A value that is instead a
    /// list of the element type is spread into its elements (one level deep). Any other value must
    /// convert to the element type on its own; a value that fits none of these is rejected.
    /// </summary>
    private static void AppendToList(BindingTarget target, Type elementType, List<object?> elements, object? value)
    {
        if (value is not null && elementType.IsInstanceOfType(value))
        {
            elements.Add(value);
        }
        else if (TryAsCollection(value, out var innerValues))
        {
            foreach (var innerValue in innerValues)
                elements.Add(ConvertToListElementType(target, elementType, innerValue));
        }
        else
        {
            elements.Add(ConvertToListElementType(target, elementType, value));
        }
    }

    /// <summary>
    /// Materializes the collected elements as an array of the element type. The array is assignable to
    /// an array parameter as well as to an <see cref="IEnumerable{T}"/> parameter.
    /// </summary>
    private static Array CreateArray(Type elementType, List<object?> elements)
    {
        var array = Array.CreateInstance(elementType, elements.Count);
        for (var i = 0; i < elements.Count; i++)
            array.SetValue(elements[i], i);

        return array;
    }

    /// <summary>
    /// Converts one value to the list element type, honoring element nullability. A null is allowed
    /// only when the element is nullable, and any other value must convert to the element type.
    /// </summary>
    private static object? ConvertToListElementType(BindingTarget target, Type elementType, object? value)
    {
        if (value is null)
        {
            if (target.IsElementNullable)
                return null;

            throw new PipelineRunException(
                $"An input element for parameter '{target.Name}' is null, but its element type is not nullable.");
        }

        if (RawValueConverter.TryConvert(value, elementType, out var converted))
            return converted;

        throw new PipelineRunException(
            $"An input element for parameter '{target.Name}' of type <{value.GetType().Name}> cannot be converted to <{elementType.Name}>.");
    }

    /// <summary>
    /// Resolves an input to its runtime value: a literal yields its raw text, a reference (step output
    /// or file) is resolved through <paramref name="resolve"/>, and a missing input yields null.
    /// </summary>
    private static ResolvedInput Resolve(InputValue? input, ReferenceResolver resolve) => input switch
    {
        null => ResolvedInput.Of(null),
        InputValue.Literal literal => ResolvedInput.Of(literal.Raw),
        InputValue.StepOutputReference reference => ResolveReference(reference, resolve),
        InputValue.FileReference reference => ResolveReference(reference, resolve),
        InputValue.UploadReference reference => ResolveReference(reference, resolve),
        InputValue.StartInputReference reference => ResolveReference(reference, resolve),
        _ => throw new PipelineRunException($"Unsupported input value kind <{input.GetType().Name}>."),
    };

    /// <summary>
    /// Resolves a reference (a step output or a file) through <paramref name="resolve"/>. A reference
    /// to a step that published nothing yields an absent input, which the callers drop; anything the
    /// resolver cannot make sense of throws a message describing the reference.
    /// </summary>
    private static ResolvedInput ResolveReference(InputValue reference, ReferenceResolver resolve) =>
        resolve(reference, out var value) switch
        {
            ReferenceResolution.Resolved => ResolvedInput.Of(value),
            ReferenceResolution.Absent => ResolvedInput.AbsentFrom(reference),
            _ => throw new PipelineRunException(UnresolvedReferenceMessage(reference)),
        };

    /// <summary>
    /// One resolved input: either a value (possibly null) or the absence of one, together with the
    /// reference that was absent so a failure can name it. Absence travels as its own state instead of
    /// as a null value, because the two mean different things to the binder.
    /// </summary>
    private readonly record struct ResolvedInput(InputValue? AbsentReference, object? Value)
    {
        internal bool IsAbsent => this.AbsentReference is not null;

        internal static ResolvedInput Of(object? value) => new(null, value);

        internal static ResolvedInput AbsentFrom(InputValue reference) => new(reference, null);
    }

    private static string UnresolvedReferenceMessage(InputValue reference) => reference switch
    {
        InputValue.StepOutputReference stepOutput =>
            $"Input references '{stepOutput.StepId}.{stepOutput.OutputName}', which is not an output of an earlier step.",
        InputValue.FileReference file =>
            $"Input references file '{file.RelativePath}', which could not be resolved.",
        InputValue.UploadReference =>
            "Input references the upload, which is not available.",
        _ => $"Input reference <{reference.GetType().Name}> could not be resolved.",
    };

    /// <summary>
    /// Views a value as a list of items, treating any enumerable other than a string as a collection.
    /// Returns <see langword="false"/> for a string, a scalar or null so the caller handles it as a
    /// single value.
    /// </summary>
    internal static bool TryAsCollection(object? value, out List<object?> items)
    {
        if (value is System.Collections.IEnumerable enumerable and not string)
        {
            items = enumerable.Cast<object?>().ToList();
            return true;
        }

        items = [];
        return false;
    }
}

/// <summary>
/// Resolves an input reference (a <c>${step_output(...)}</c> or a <c>${file(...)}</c>) to its runtime
/// value. May throw a <see cref="PipelineRunException"/> for a more specific failure than the binder
/// can describe.
/// </summary>
/// <param name="reference">The reference to resolve.</param>
/// <param name="value">The resolved value, set only for <see cref="ReferenceResolution.Resolved"/>.</param>
/// <returns>How the reference resolved in the current context.</returns>
internal delegate ReferenceResolution ReferenceResolver(InputValue reference, out object? value);

/// <summary>
/// The outcome of resolving a single input reference.
/// </summary>
internal enum ReferenceResolution
{
    /// <summary>The reference resolved to a value, which may itself be null.</summary>
    Resolved,

    /// <summary>
    /// The reference points at a step that ran no process and therefore published nothing, which is
    /// what a skipped step does, or at a start input without an answer. There is no value, and that is
    /// not an error: the input contributes nothing instead of failing the step.
    /// </summary>
    Absent,

    /// <summary>The reference names no step, no output or no resolvable resource, which is an error.</summary>
    Unresolvable,
}
