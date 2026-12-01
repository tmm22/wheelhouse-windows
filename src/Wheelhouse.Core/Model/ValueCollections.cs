namespace Wheelhouse.Core;

/// A list that compares by contents, giving the model the value semantics Swift arrays have.
/// Model records use it so that <c>==</c> on a design compares every element.
public sealed class ValueList<T> : List<T>, IEquatable<ValueList<T>>
{
    public ValueList() { }
    public ValueList(IEnumerable<T> items) : base(items) { }

    public bool Equals(ValueList<T>? other) =>
        other is not null && (ReferenceEquals(this, other) || (Count == other.Count && this.SequenceEqual(other)));

    public override bool Equals(object? obj) => obj is ValueList<T> other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Count);
        for (int i = 0; i < Math.Min(Count, 8); i++) hash.Add(this[i]);
        return hash.ToHashCode();
    }
}

/// Encoded image data keyed by asset id. Asset bytes are immutable by convention (never modify an
/// array after adding it; add a new asset instead), so copies of a design can share them.
public sealed class AssetMap : Dictionary<Guid, byte[]>, IEquatable<AssetMap>
{
    public AssetMap() { }
    public AssetMap(IDictionary<Guid, byte[]> items) : base(items) { }

    public bool Equals(AssetMap? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        if (Count != other.Count) return false;
        foreach (var (key, value) in this)
        {
            if (!other.TryGetValue(key, out var otherValue)) return false;
            if (!ReferenceEquals(value, otherValue) && !value.AsSpan().SequenceEqual(otherValue)) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is AssetMap other && Equals(other);

    public override int GetHashCode() => Count;
}
