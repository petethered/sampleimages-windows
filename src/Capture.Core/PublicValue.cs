namespace Capture.Core;

/// <summary>A value that is safe to log as is: wrap it with <see cref="Log.Public"/>.</summary>
public readonly record struct PublicValue(object? Value);
