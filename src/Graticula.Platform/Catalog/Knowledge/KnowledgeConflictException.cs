using System;

namespace Graticula.Platform.Catalog.Knowledge;

/// <summary>Somebody else changed or removed meanwhile what was to be changed — ADR-388 §5.3. Its message is said to the member.</summary>
public sealed class KnowledgeConflictException : Exception
{
    /// <summary>With no message.</summary>
    public KnowledgeConflictException()
    {
    }

    /// <summary>With what happened.</summary>
    /// <param name="message">It.</param>
    public KnowledgeConflictException(string message)
        : base(message)
    {
    }

    /// <summary>With what happened and why.</summary>
    /// <param name="message">It.</param>
    /// <param name="innerException">Why.</param>
    public KnowledgeConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
