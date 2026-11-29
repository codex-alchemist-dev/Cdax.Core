namespace Cdax.Core;

/// <summary>What a component is for.</summary>
public enum ComponentKind
{
    /// <summary>Part of the kernel. Always enabled.</summary>
    Kernel,

    /// <summary>A feature of the host application.</summary>
    Feature,

    /// <summary>An implementation of an infrastructure role, such as a storage or transport provider.</summary>
    Provider,

    /// <summary>An adapter between two contracts.</summary>
    Adapter,

    /// <summary>A user-interface element rendered by a host client.</summary>
    ClientPane,
}
