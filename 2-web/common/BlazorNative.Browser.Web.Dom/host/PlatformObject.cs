using System.Runtime.CompilerServices;
using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// The JavaScript object of a platform object (Web IDL §3.8, Browser-Plan §3.7): a preset object with two inline slots
/// for expandos, holding its native (an engine node, held both ways through <see cref="BlazorNative.Dom.Node.HostData"/>,
/// or a browser-side <see cref="DomNative"/>) and its interface, which brand checks test. A legacy platform object
/// (indexed or named properties: collections, <c>dataset</c>, a style declaration) answers those through its
/// <see cref="LegacyNative"/>, and never fills an inline cache for them.
/// </summary>
public sealed class PlatformObject : Preset2
{
    public readonly object Native;
    public readonly InterfaceInfo Info;
    private readonly LegacyNative _legacy;

    /// <summary>The object's listeners; null until one is added.</summary>
    public EventTargetData Events;

    /// <summary>[SameObject] attributes' values by the index the generator gives each; null until one is read.</summary>
    public JsValue[] SameObjects;

    public PlatformObject(Shape shape, object native, InterfaceInfo info) : base(shape)
    {
        Native = native;
        Info = info;
        _legacy = native as LegacyNative;
        if (_legacy == null && info.LegacyOf?.Invoke(native) is { } own)
        {
            _legacy = own;
            own.Wrapper = this;
        }
    }

    public override string BuiltinTag => Info.Name;

    // ---- legacy platform objects (Web IDL §3.9): indexed and named properties

    public override bool HasOrdinaryKeys => _legacy == null;

    public override bool IsExoticKey(object key) => _legacy != null && key is string s && (IsIndex(s, out _) && _legacy.HasIndexedProperties || _legacy.HasNamedProperties && _legacy.IsSupportedName(s));

    private static bool IsIndex(string s, out uint index) => Conversions.TryGetArrayIndex(s, out index);

    public override bool TryGetOwnSlot(object key, out JsValue value, out PropertyFlags flags)
    {
        if (_legacy != null && key is string s)
        {
            // An array index is a named property's name on an object with no indexed properties (Storage's "9").
            if (IsIndex(s, out uint index) && _legacy.HasIndexedProperties)
            {
                if (_legacy.TryGetIndexed(index, out value))
                {
                    flags = PropertyFlags.Enumerable | PropertyFlags.Configurable | (_legacy.HasIndexedSetter ? PropertyFlags.Writable : 0);
                    return true;
                }
                flags = 0;
                value = default;
                return false;
            }
            else if (_legacy.HasNamedProperties && NamedVisible(s) && _legacy.TryGetNamed(s, out value))
            {
                flags = (_legacy.NamedEnumerable ? PropertyFlags.Enumerable : 0) | PropertyFlags.Configurable | (_legacy.HasNamedSetter ? PropertyFlags.Writable : 0);
                return true;
            }
        }
        return OrdinaryTryGetOwnSlot(key, out value, out flags);
    }

    /// <summary>The named property visibility algorithm (§3.9): not shadowed by an own property, nor, without [LegacyOverrideBuiltIns], by the prototype chain.</summary>
    private bool NamedVisible(string name)
    {
        if (OrdinaryTryGetOwnSlot(name, out _, out _))
            return false;
        return _legacy.OverrideBuiltIns || GetPrototypeOf() is not { } proto || !proto.HasProperty(name);
    }

    public override bool DefineOwnProperty(object key, in PropertyDescriptor desc)
    {
        if (_legacy != null && key is string s)
        {
            if (IsIndex(s, out uint index) && _legacy.HasIndexedProperties)
            {
                if (!_legacy.HasIndexedSetter || desc.IsAccessor)
                    return false;
                return _legacy.SetIndexed(index, desc.Value);
            }
            if (_legacy.HasNamedSetter && (_legacy.OverrideBuiltIns || !OrdinaryTryGetOwnSlot(s, out _, out _)))
            {
                if (desc.IsAccessor)
                    return false;
                _legacy.SetNamed(s, desc.Value);
                return true;
            }
            if (_legacy.HasNamedProperties && !_legacy.OverrideBuiltIns && _legacy.IsSupportedName(s) && !OrdinaryTryGetOwnSlot(s, out _, out _))
                return false;
        }
        return OrdinaryDefineOwnProperty(key, desc);
    }

    public override bool Set(object key, JsValue value, JsValue receiver)
    {
        if (_legacy != null && key is string s && receiver.O == this)
        {
            if (IsIndex(s, out uint index) && _legacy.HasIndexedSetter)
                return _legacy.SetIndexed(index, value);
            if (_legacy.HasNamedSetter && !(IsIndex(s, out _) && _legacy.HasIndexedProperties) && (_legacy.OverrideBuiltIns || !OrdinaryTryGetOwnSlot(s, out _, out _)))
            {
                _legacy.SetNamed(s, value);
                return true;
            }
        }
        return base.Set(key, value, receiver);
    }

    public override bool Delete(object key)
    {
        if (_legacy != null && key is string s)
        {
            if (IsIndex(s, out uint index) && _legacy.HasIndexedProperties)
                return !_legacy.TryGetIndexed(index, out _);
            if (_legacy.HasNamedProperties && NamedVisible(s) && _legacy.IsSupportedName(s))
                return _legacy.HasNamedDeleter && _legacy.DeleteNamed(s);
        }
        return OrdinaryDelete(key);
    }

    protected override void AddIndexKeys(List<uint> indices)
    {
        if (_legacy is { HasIndexedProperties: true })
        {
            int length = _legacy.Length;
            for (uint i = 0; i < length; i++)
                indices.Add(i);
        }
    }

    protected override void AddVirtualKeys(List<object> strings)
    {
        if (_legacy is { HasNamedProperties: true, NamedEnumerable: true } && _legacy.SupportedNames() is { } names)
        {
            foreach (string name in names)
            {
                if (!OrdinaryTryGetOwnSlot(name, out _, out _))
                    strings.Add(name);
            }
        }
    }

    public override bool PreventExtensions() => _legacy == null && base.PreventExtensions();

    /// <summary>The wrapper's interface is a descendant of (or is) interface <paramref name="id"/> at <paramref name="depth"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Is(int id, int depth) => Info.Is(id, depth);
}

/// <summary>A browser-side native (an event, a collection, a token list): the platform object it is held by, made with it.</summary>
public abstract class DomNative
{
    public PlatformObject Wrapper { get; internal set; }
}

/// <summary>
/// The native of a legacy platform object (Web IDL §3.9): its indexed properties (a getter and maybe a setter) and named
/// properties (a getter, maybe a setter and deleter), which <see cref="PlatformObject"/> exposes as own properties.
/// </summary>
public abstract class LegacyNative : DomNative
{
    public virtual bool HasIndexedProperties => false;
    public virtual bool HasIndexedSetter => false;
    public virtual bool HasNamedProperties => false;
    public virtual bool HasNamedSetter => false;
    public virtual bool HasNamedDeleter => false;

    /// <summary>[LegacyOverrideBuiltIns]: named properties shadow the prototype chain (<c>DOMStringMap</c>).</summary>
    public virtual bool OverrideBuiltIns => false;

    /// <summary>Not [LegacyUnenumerableNamedProperties]: names listed by own property keys.</summary>
    public virtual bool NamedEnumerable => true;

    public virtual int Length => 0;
    public virtual bool TryGetIndexed(uint index, out JsValue value)
    {
        value = default;
        return false;
    }

    public virtual bool SetIndexed(uint index, JsValue value) => false;
    public virtual bool IsSupportedName(string name) => false;

    public virtual bool TryGetNamed(string name, out JsValue value)
    {
        value = default;
        return false;
    }

    public virtual void SetNamed(string name, JsValue value)
    {
    }

    public virtual bool DeleteNamed(string name) => false;
    public virtual IEnumerable<string> SupportedNames() => null;
}
