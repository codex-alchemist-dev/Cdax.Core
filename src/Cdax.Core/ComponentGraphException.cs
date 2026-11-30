namespace Cdax.Core;

/// <summary>A component graph that cannot start: duplicate ids, or unknown, self or disabled dependencies. A cycle of hard dependencies is allowed and is not an error.</summary>
public sealed class ComponentGraphException(string message) : InvalidOperationException(message);
