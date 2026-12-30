using System;

namespace Graticula.Providers.PostGis;

/// <summary>A join with a row for each match would number its rows past what a client reads exactly — ADR-368 §5.2.</summary>
public sealed class JoinTooLargeException : Exception
{
    /// <summary>Creates it.</summary>
    public JoinTooLargeException()
    {
    }

    /// <summary>Creates it with its sentence.</summary>
    /// <param name="message">The sentence.</param>
    public JoinTooLargeException(string message)
        : base(message)
    {
    }

    /// <summary>Creates it with its sentence and cause.</summary>
    /// <param name="message">The sentence.</param>
    /// <param name="innerException">The cause.</param>
    public JoinTooLargeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
