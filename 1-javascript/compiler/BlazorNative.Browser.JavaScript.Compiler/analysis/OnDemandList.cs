using System.Collections;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>A list that is no object until its first item: most of a page's functions are never called, and their lists
/// stay empty (Memory-Plan ME22).</summary>
/// <remarks>A mutable struct: a field that is not <c>readonly</c>, added to in place, never through a copy.</remarks>
struct OnDemandList<T> : IEnumerable<T>
{
    static readonly List<T> None = [];
    List<T> items;

    public readonly int Count => items?.Count ?? 0;
    public readonly T this[int index] => (items ?? None)[index];

    public void Add(T item) => (items ??= []).Add(item);

    public readonly int IndexOf(T item) => items?.IndexOf(item) ?? -1;
    public readonly int LastIndexOf(T item) => items?.LastIndexOf(item) ?? -1;
    public readonly bool Contains(T item) => items?.Contains(item) ?? false;

    public readonly void Remove(T item) => items?.Remove(item);
    public readonly void RemoveAll(Predicate<T> match) => items?.RemoveAll(match);

    /// <summary>Lets go of the items and their storage.</summary>
    public void Clear() => items = null;

    public readonly List<T>.Enumerator GetEnumerator() => (items ?? None).GetEnumerator();
    readonly IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();
    readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
