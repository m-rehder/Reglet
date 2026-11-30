namespace Reglet;

/// <summary>Options for the ODS writer.</summary>
public sealed record OdsWriteOptions : WriteOptions
{
    /// <summary>Default options.</summary>
    public static OdsWriteOptions Default { get; } = new();
}
